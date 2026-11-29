using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using LibVLCSharp.Shared;

namespace TruckRadio.Audio;

// Only fetched media bytes reach libVLC for decoding: never a network URL or playlist text.
internal sealed class ControlledInput : MediaInput
{
    readonly Channel<byte[]> queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(32) { SingleReader = true, SingleWriter = true });
    readonly CancellationTokenSource cancellation = new();
    readonly ControlledHttp http;
    readonly object nativeGate = new();
    readonly byte[] rewind = new byte[4*1024*1024];
    long position, tail;
    byte[]? current;
    int offset;
    long lastHlsSequence = -1;
    long? hlsDiscontinuitySequence;
    string? lastInit;
    public Task Producer { get; private set; } = Task.CompletedTask;
    public string? Error { get; private set; }
    public AudioFailure? Failure { get; private set; }
    public string Demux { get; private set; } = "";
    private readonly TaskCompletionSource<string> formatReady=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly MemoryStream prefix=new();
    private bool automatic;
    private AudioFormat? verified;
    private CancellationTokenSource? detectionDeadline;
    public Task<string> FormatReady=>formatReady.Task;
    public long Downloaded;
    // Real bounded rewind support also tells imem that the input is paceable.
    // An unseekable imem source is classified as live/unpaceable by VLC 3 and can
    // overrun decoder FIFOs when the synthetic PCM sink applies backpressure.
    public ControlledInput(Uri? labOrigin = null) { CanSeek = true; http = new ControlledHttp(labOrigin); }
    public IReadOnlyList<string> Requests => http.Requests;
    public void Start(Uri uri, string demux)
    {
        // demux is chosen by the host's fixed format enum, not by catalog options.
        if (demux is not ("mpga" or "aac" or "ts" or "mp4")) throw new InvalidDataException("Unsupported format");
        Demux = demux;
        formatReady.TrySetResult(demux);
        StartProducer(uri);
    }
    public void StartAuto(Uri uri,AudioFormat? verifiedFormat)
    {
        automatic=true;verified=verifiedFormat is AudioFormat.Auto?null:verifiedFormat;
        detectionDeadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        detectionDeadline.CancelAfter(TimeSpan.FromSeconds(8));
        StartProducer(uri);
    }
    private void StartProducer(Uri uri)
    {
        Producer = Task.Run(async () =>
        {
            try {
                await Fetch(uri, 0, cancellation.Token);
                if(automatic&&Demux.Length==0)throw new StreamFormatException("FORMAT_UNKNOWN");
                queue.Writer.TryComplete();
            }
            catch (Exception) when (cancellation.IsCancellationRequested) {formatReady.TrySetCanceled(cancellation.Token);queue.Writer.TryComplete();}
            catch (Exception e) {
                bool detecting=automatic&&Demux.Length==0;
                string? timeoutCode=detecting&&e is OperationCanceledException
                    ?http.Phase!="response-body"?"STREAM_RESPONSE_TIMEOUT":http.ReceivedBytes==0?"STREAM_DATA_TIMEOUT":"FORMAT_TIMEOUT":null;
                Error = e.GetType().Name;
                Failure = AudioFailure.Capture(0,timeoutCode is "STREAM_RESPONSE_TIMEOUT" or "STREAM_DATA_TIMEOUT"?"transport":e is StreamFormatException||timeoutCode is not null?"format-detection":"transport",e,timeoutCode)
                    with {TransportPhase=http.Phase,ReceivedBytes=http.ReceivedBytes};
                formatReady.TrySetException(e);queue.Writer.TryComplete(e);
            }
        });
    }
    async Task Emit(byte[] data, CancellationToken token)
    {
        if(automatic&&Demux.Length==0) {
            int take=Math.Min(data.Length,32768-(int)prefix.Length);
            prefix.Write(data,0,take);
            string? detected=StreamFormatDetector.Detect(prefix.GetBuffer().AsSpan(0,(int)prefix.Length));
            // Evidence is only a fallback at the bounded prefix limit. Real bytes
            // override an old hint, so changed MP3/AAC streams need no retry loop.
            if(detected is null&&prefix.Length==32768&&verified is {} hint)detected=StreamFormatDetector.Demux(hint);
            if(detected is null) {
                if(prefix.Length==32768)throw new StreamFormatException("FORMAT_UNKNOWN");
                return;
            }
            Demux=detected;detectionDeadline!.CancelAfter(Timeout.InfiniteTimeSpan);formatReady.TrySetResult(detected);
            byte[] combined=new byte[prefix.Length+data.Length-take];
            prefix.GetBuffer().AsSpan(0,(int)prefix.Length).CopyTo(combined);
            data.AsSpan(take).CopyTo(combined.AsSpan((int)prefix.Length));prefix.SetLength(0);data=combined;
        }
        for (int i = 0; i < data.Length; i += 32768)
        {
            var block = data.AsSpan(i, Math.Min(32768, data.Length-i)).ToArray();
            await queue.Writer.WriteAsync(block, token);
            Interlocked.Add(ref Downloaded, block.Length);
        }
    }
    async Task Fetch(Uri uri, int depth, CancellationToken token)
    {
        if(automatic)token=detectionDeadline!.Token;
        if (depth > 3) throw new InvalidDataException("Playlist nesting limit");
        var opened = await http.Open(uri, token);
        using var response = opened.Response;
        using var stream = await response.Content.ReadAsStreamAsync(token);
        string type = response.Content.Headers.ContentType?.MediaType ?? "";
        if (type.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) || opened.FinalUri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
        {
            using var memory = new MemoryStream();
            var buffer = new byte[32768];
            while (true)
            {
                int n = await http.ReadBody(stream, buffer, token);
                if (n == 0) break;
                if (memory.Length+n > 524288) throw new InvalidDataException("Playlist size limit");
                memory.Write(buffer, 0, n);
            }
            bool live = await Playlist(Encoding.UTF8.GetString(memory.ToArray()), opened.FinalUri, depth, token);
            Uri basis = opened.FinalUri;
            while (live)
            {
                await Task.Delay(TimeSpan.FromSeconds(1),token);
                var next = await http.Open(basis,token);
                using var nextResponse = next.Response;
                using var nextStream = await nextResponse.Content.ReadAsStreamAsync(token);
                using var nextMemory = new MemoryStream();
                while (true)
                {
                    int n = await http.ReadBody(nextStream, buffer, token);
                    if (n==0) break;
                    if (nextMemory.Length+n > 524288) throw new InvalidDataException("Playlist size limit");
                    nextMemory.Write(buffer,0,n);
                }
                basis = next.FinalUri;
                live = await Playlist(Encoding.UTF8.GetString(nextMemory.ToArray()),basis,depth,token);
            }
            return;
        }
        // Direct radio stream. Strip ICY metadata in C#, never give it to native networking.
        int interval = response.Headers.TryGetValues("icy-metaint", out var values) ? int.Parse(values.Single()) : 0;
        if (interval is <0 or >1048576) throw new InvalidDataException("Invalid ICY interval");
        int remaining = interval;
        var block = new byte[32768];
        if(automatic&&interval==0) {
            using var lookahead=new MemoryStream();
            while(lookahead.Length<512) {
                int count=await http.ReadBody(stream,block.AsMemory(0,512-(int)lookahead.Length),token);
                if(count==0)break;lookahead.Write(block,0,count);
            }
            string head=Encoding.UTF8.GetString(lookahead.ToArray()).TrimStart('\ufeff',' ','\r','\n');
            if(head.StartsWith("#EXTM3U")||head.StartsWith("[playlist]",StringComparison.OrdinalIgnoreCase)) {
                while(true) {
                    int count=await http.ReadBody(stream,block,token);if(count==0)break;
                    if(lookahead.Length+count>524288)throw new StreamFormatException("PLAYLIST_SIZE_LIMIT");
                    lookahead.Write(block,0,count);
                }
                string text=Encoding.UTF8.GetString(lookahead.ToArray()).TrimStart('\ufeff');
                if(head.StartsWith("#EXTM3U"))await Playlist(text,opened.FinalUri,depth,token);
                else {
                    var match=Regex.Match(text,@"(?im)^File\d+=(.+)$");
                    if(!match.Success)throw new StreamFormatException("INVALID_PLAYLIST");
                    await Fetch(new Uri(opened.FinalUri,match.Groups[1].Value.Trim()),depth+1,token);
                }
                return;
            }
            if(lookahead.Length>0)await Emit(lookahead.ToArray(),token);
        }
        while (true)
        {
            int n = await http.ReadBody(stream, block.AsMemory(0, interval > 0 ? Math.Min(block.Length, remaining) : block.Length), token);
            if (n == 0) return;
            await Emit(block.AsSpan(0,n).ToArray(), token);
            if (interval > 0 && (remaining -= n) == 0)
            {
                byte[] length = new byte[1];
                if (await http.ReadBody(stream, length, token) == 0) return;
                int toSkip = length[0]*16;
                while (toSkip > 0)
                {
                    int skip = await http.ReadBody(stream, block.AsMemory(0, Math.Min(toSkip, block.Length)), token);
                    if (skip == 0) throw new EndOfStreamException("Truncated ICY metadata");
                    toSkip -= skip;
                }
                remaining = interval;
            }
        }
    }
    static Dictionary<string,string> Attributes(string line)
    {
        var result = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(line[(line.IndexOf(':')+1)..], "([A-Z0-9-]+)=(\"[^\"]*\"|[^,]+)"))
            if (!result.TryAdd(match.Groups[1].Value, match.Groups[2].Value.Trim('"'))) throw new InvalidDataException("Duplicate attribute");
        return result;
    }
    async Task<bool> Playlist(string text, Uri basis, int depth, CancellationToken token)
    {
        if (!text.TrimStart('\ufeff').StartsWith("#EXTM3U")) throw new InvalidDataException("Invalid HLS playlist");
        string[] lines = text.TrimStart('\ufeff').Split('\n').Select(x=>x.Trim()).Where(x=>x.Length>0).ToArray();
        if (lines.Length > 20000) throw new InvalidDataException("Playlist entry limit");
        if(!lines.Any(x=>x.StartsWith("#EXT-X-",StringComparison.Ordinal))) {
            var next=lines.FirstOrDefault(x=>!x.StartsWith('#'))??throw new InvalidDataException("Empty playlist");
            await Fetch(new Uri(basis,next),depth+1,token);return false;
        }
        // Master playlists: take the first audio-only or muxed variant for this prototype.
        int master = Array.FindIndex(lines, x=>x.StartsWith("#EXT-X-STREAM-INF:"));
        if (master >= 0)
        {
            if (master+1 >= lines.Length || lines[master+1].StartsWith('#')) throw new InvalidDataException("Invalid variant URI");
            await Fetch(new Uri(basis, lines[master+1]), depth+1, token);
            return false;
        }
        // Full segments, VOD or sliding live window. Unsupported constructs fail closed.
        var counterTags=lines.Where(x=>x.StartsWith("#EXT-X-DISCONTINUITY-SEQUENCE:",StringComparison.Ordinal)).ToArray();
        long counter=0;
        if(counterTags.Length>1||counterTags.Length==1&&!long.TryParse(counterTags[0].Split(':')[1],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out counter))
            throw new InvalidDataException("Invalid HLS discontinuity sequence");
        if(lastHlsSequence>=0&&hlsDiscontinuitySequence!=counter)throw new InvalidDataException("HLS discontinuity sequence changed; reconnect required");
        hlsDiscontinuitySequence=counter;
        byte[]? key = null;
        byte[]? iv = null;
        long sequence = 0;
        int segments = 0;
        foreach (string line in lines)
        {
            token.ThrowIfCancellationRequested();
            if (line.StartsWith("#EXT-X-BYTERANGE") || line=="#EXT-X-DISCONTINUITY" || line.StartsWith("#EXT-X-PART") || line.StartsWith("#EXT-X-SESSION-KEY"))
                throw new InvalidDataException("Unsupported HLS construct");
            if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:")) sequence = long.Parse(line.Split(':')[1]);
            else if (line.StartsWith("#EXT-X-KEY:"))
            {
                var a = Attributes(line);
                if (a["METHOD"] == "NONE") { key = null; iv = null; continue; }
                if (a["METHOD"] != "AES-128" || a.TryGetValue("KEYFORMAT", out var format) && format != "identity") throw new InvalidDataException("Unsupported HLS encryption");
                key = await http.Bytes(new Uri(basis, a["URI"]), 16, token);
                if (key.Length != 16) throw new InvalidDataException("AES key must contain 16 bytes");
                iv = a.TryGetValue("IV", out var value) ? Convert.FromHexString(value.StartsWith("0x") ? value[2..] : value) : null;
                if (iv is not null && iv.Length != 16) throw new InvalidDataException("Invalid AES IV");
            }
            else if (line.StartsWith("#EXT-X-MAP:"))
            {
                var a = Attributes(line);
                if (a.ContainsKey("BYTERANGE") || key is not null) throw new InvalidDataException("Unsupported init encryption/range");
                var initUri=new Uri(basis,a["URI"]);
                http.Validate(initUri);
                if(lastInit!=initUri.AbsoluteUri)
                {
                    if(lastInit is not null) throw new InvalidDataException("Init map change requires a new session");
                    await Emit(await http.Bytes(initUri,1048576,token),token);
                    lastInit=initUri.AbsoluteUri;
                }
            }
            else if (!line.StartsWith('#'))
            {
                if (++segments > 5000) throw new InvalidDataException("Segment count limit");
                if(sequence<0) throw new InvalidDataException("Negative media sequence");
                if(sequence<=lastHlsSequence) { sequence++;continue; }
                if(lastHlsSequence>=0 && sequence!=lastHlsSequence+1) throw new InvalidDataException("Live segment gap requires reconnect");
                byte[] bytes = await http.Bytes(new Uri(basis, line), 16777216, token);
                if (key is not null)
                {
                    var actualIv = iv?.ToArray() ?? new byte[16];
                    if (iv is null) System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(actualIv.AsSpan(8), sequence);
                    using var aes = Aes.Create(); aes.Key = key;
                    bytes = aes.DecryptCbc(bytes, actualIv, PaddingMode.PKCS7);
                }
                await Emit(bytes, token);
                lastHlsSequence=sequence;
                sequence++;
            }
        }
        if (segments == 0) throw new InvalidDataException("No HLS segments");
        return !lines.Contains("#EXT-X-ENDLIST");
    }
    public void Cancel() { cancellation.Cancel();formatReady.TrySetCanceled(cancellation.Token);queue.Writer.TryComplete(); }
    public override bool Open(out ulong size) { size = ulong.MaxValue; return true; }
    public override int Read(IntPtr buffer, uint length)
    {
        try
        {
            lock(nativeGate)
            {
                if(position<tail)
                {
                    int count=(int)Math.Min(Math.Min(length,int.MaxValue),tail-position);
                    int index=(int)(position%rewind.Length),first=Math.Min(count,rewind.Length-index);
                    Marshal.Copy(rewind,index,buffer,first);
                    if(count>first) Marshal.Copy(rewind,0,IntPtr.Add(buffer,first),count-first);
                    position+=count;return count;
                }
                if (current is null || offset == current.Length) { current = queue.Reader.ReadAsync(cancellation.Token).AsTask().GetAwaiter().GetResult(); offset = 0; }
                int n = Math.Min((int)Math.Min(length, int.MaxValue), current.Length-offset);
                Marshal.Copy(current, offset, buffer, n);
                int indexWrite=(int)(tail%rewind.Length),firstWrite=Math.Min(n,rewind.Length-indexWrite);
                Array.Copy(current,offset,rewind,indexWrite,firstWrite);
                if(n>firstWrite) Array.Copy(current,offset+firstWrite,rewind,0,n-firstWrite);
                tail+=n;position=tail;offset+=n;return n;
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ChannelClosedException) { return Error is null ? 0 : -1; }
        catch { return -1; } // no managed exception may cross native callback boundary
    }
    public override bool Seek(ulong target)
    {
        lock(nativeGate)
        {
            if(target>long.MaxValue || (long)target<Math.Max(0,tail-rewind.Length) || (long)target>tail) return false;
            position=(long)target;return true;
        }
    }
    public override void Close() { }
    protected override void Dispose(bool disposing)
    {
        Cancel();
        if (disposing) { http.Dispose();detectionDeadline?.Dispose();prefix.Dispose(); cancellation.Dispose(); }
        base.Dispose(disposing);
    }
}

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace TruckRadio.Audio;

/// <summary>Verified original effects, decoded offline; bounded streaming buffers, no runtime network.</summary>
public sealed class OriginalRadioNoise : IDisposable
{
    private readonly PcmLoop geographic,transition;
    private OriginalRadioNoise(PcmLoop geographic,PcmLoop transition) {this.geographic=geographic;this.transition=transition;}
    public static OriginalRadioNoise Load(string directory)
    {
        var path=Path.Combine(directory,"prepared.json");
        if(new FileInfo(path).Length>4096)throw new InvalidDataException("Noise manifest is too large");
        using var json=JsonDocument.Parse(File.ReadAllBytes(path));var root=json.RootElement;
        if(root.GetProperty("schemaVersion").GetInt32()!=1||root.GetProperty("sampleRate").GetInt32()!=48000||
            root.GetProperty("channels").GetInt32()!=2||root.GetProperty("format").GetString()!="s16le")
            throw new InvalidDataException("Unsupported original noise format");
        var files=root.GetProperty("files");
        var geo=PcmLoop.Open(directory,"whitestatic",files.GetProperty("whitestatic"));
        try {return new(geo,PcmLoop.Open(directory,"radio_switch",files.GetProperty("radio_switch")));}
        catch {geo.Dispose();throw;}
    }
    internal void Geographic(out double left,out double right)=>geographic.Next(out left,out right);
    internal void Transition(out double left,out double right)=>transition.Next(out left,out right);
    public void Dispose() {try {geographic.Dispose();}finally {transition.Dispose();}}

    private sealed class PcmLoop(FileStream stream) : IDisposable
    {
        private readonly byte[] buffer=new byte[65536];
        private int offset,length;
        public static PcmLoop Open(string directory,string name,JsonElement row)
        {
            if(row.GetProperty("file").GetString()!=name+".pcm")throw new InvalidDataException("Unexpected noise file");
            var stream=new FileStream(Path.Combine(directory,name+".pcm"),FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
            try {
                if(stream.Length is <=0 or >134217728||stream.Length%4!=0||stream.Length!=row.GetProperty("bytes").GetInt64()||
                    !Convert.ToHexString(SHA256.HashData(stream)).Equals(row.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Original noise file is damaged or not prepared");
                stream.Position=0;return new(stream);
            }catch {stream.Dispose();throw;}
        }
        public void Next(out double left,out double right)
        {
            if(offset==length) {
                if(stream.Position==stream.Length)stream.Position=0;
                length=(int)Math.Min(buffer.Length,stream.Length-stream.Position);
                stream.ReadExactly(buffer.AsSpan(0,length));offset=0;
            }
            left=BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(offset,2))/32768.0;
            right=BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(offset+2,2))/32768.0;
            offset+=4;
        }
        public void Dispose()=>stream.Dispose();
    }
}

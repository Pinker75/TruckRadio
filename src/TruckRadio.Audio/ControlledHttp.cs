using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.IO;

namespace TruckRadio.Audio;

// Port of the accepted stage-1 controlled transport. No native networking.
internal sealed class ControlledHttp : IDisposable
{
    readonly HttpClient client;
    readonly Uri? labOrigin;
    private string phase = "not-started";
    private long receivedBytes;
    public string Phase => Volatile.Read(ref phase);
    public long ReceivedBytes => Interlocked.Read(ref receivedBytes);
    private readonly Queue<string> requests = new();
    public IReadOnlyList<string> Requests { get { lock(requests) return requests.ToArray(); } }
    public ControlledHttp(Uri? labOrigin = null,
        Func<string,CancellationToken,Task<IPAddress[]>>? resolveForTest = null,
        Func<IPAddress,int,CancellationToken,Task<Stream>>? dialForTest = null)
    {
        this.labOrigin = labOrigin;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.Zero,
            MaxConnectionsPerServer = 4
        };
        handler.ConnectCallback = async (context, token) =>
        {
            // Resolve once, validate every address, then dial that numeric IP.
            string host = context.DnsEndPoint.Host;
            bool lab = labOrigin is not null && host == "127.0.0.1" && context.DnsEndPoint.Port == labOrigin.Port && context.InitialRequestMessage.RequestUri?.Scheme==labOrigin.Scheme;
            Volatile.Write(ref phase,"dns");
            IPAddress[] addresses = IPAddress.TryParse(host, out var ip) ? [ip] :
                await (resolveForTest is null ? Dns.GetHostAddressesAsync(host, token) : resolveForTest(host,token));
            if (addresses.Length == 0 || addresses.Any(a => !lab && !PublicAddress(a))) throw new InvalidDataException("DNS returned a prohibited address");
            Exception? last = null;
            foreach (var address in addresses)
            {
                Volatile.Write(ref phase,"tcp-connect");
                if (dialForTest is not null) return await dialForTest(address,context.DnsEndPoint.Port,token);
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try { await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), token); Volatile.Write(ref phase,"tls-or-response-headers"); return new NetworkStream(socket, ownsSocket: true); }
                catch (Exception e) { socket.Dispose(); last = e; token.ThrowIfCancellationRequested(); }
            }
            throw new IOException("Could not connect to validated address", last);
        };
        client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }
    public static bool PublicAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        byte[] b = ip.GetAddressBytes();
        if (b.Length == 4)
        {
            return !(b[0] is 0 or 10 or 127 || b[0] >= 224 || b[0] == 100 && b[1] is >=64 and <=127 ||
                b[0] == 169 && b[1] == 254 || b[0] == 172 && b[1] is >=16 and <=31 ||
                b[0] == 192 && (b[1] == 168 || b[1] == 0 && b[2] is 0 or 2 || b[1] == 88 && b[2] == 99) ||
                b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100) || b[0] == 203 && b[1] == 0 && b[2] == 113);
        }
        // Conservative global-unicast subset; reject mapped/private/link-local,
        // transition, documentation and special-purpose ranges, including scoped IPs.
        return ip.ScopeId == 0 && (b[0] & 0xe0) == 0x20 &&
            !(b[0] == 0x20 && b[1] == 1 && (b[2] <= 1 || b[2] == 0x0d && b[3] == 0xb8) ||
              b[0] == 0x20 && b[1] == 2 || b[0] == 0x3f && (b[1] & 0xf0) == 0xf0);
    }
    public void Validate(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidDataException("Only HTTP(S) URLs without credentials/fragments are supported");
        if (labOrigin is not null && uri.Scheme==labOrigin.Scheme && uri.Host == "127.0.0.1" && uri.Port == labOrigin.Port) return;
        if (uri.IsLoopback || uri.Host.TrimEnd('.').Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && !PublicAddress(address))
            throw new InvalidDataException("Prohibited target address");
    }
    public async Task<(HttpResponseMessage Response, Uri FinalUri)> Open(Uri uri, CancellationToken token)
    {
        for (int redirects = 0; redirects <= 5; redirects++)
        {
            Validate(uri);
            Volatile.Write(ref phase,"request");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("Icy-MetaData", "1");
            request.Headers.UserAgent.ParseAdd("TruckRadio/0.4-lab");
            lock(requests) { if(requests.Count==128) requests.Dequeue(); requests.Enqueue("http-request"); }
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            Volatile.Write(ref phase,"response-body");
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                Uri next;
                try { next=response.Headers.Location is { } location ? new Uri(uri,location) : throw new InvalidDataException("Missing redirect location"); }
                finally { response.Dispose(); }
                if (uri.Scheme == "https" && next.Scheme != "https") throw new InvalidDataException("TLS downgrade rejected");
                uri = next;
                continue;
            }
            if (!response.IsSuccessStatusCode) { var status=response.StatusCode;response.Dispose(); throw new HttpRequestException("Non-success HTTP status",null,status); }
            return (response, uri);
        }
        throw new InvalidDataException("Redirect limit exceeded");
    }
    public async Task<byte[]> Bytes(Uri uri, int limit, CancellationToken token)
    {
        var result = await Open(uri, token);
        using var response = result.Response;
        using var stream = await response.Content.ReadAsStreamAsync(token);
        using var output = new MemoryStream();
        var buffer = new byte[32768];
        while (true)
        {
            int count = await ReadBody(stream, buffer, token);
            if (count == 0) return output.ToArray();
            if (output.Length + count > limit) throw new InvalidDataException("Resource size limit exceeded");
            output.Write(buffer, 0, count);
        }
    }
    public static async Task<int> Read(Stream stream, Memory<byte> buffer, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        return await stream.ReadAsync(buffer, timeout.Token);
    }
    public async Task<int> ReadBody(Stream stream, Memory<byte> buffer, CancellationToken token)
    {
        int count = await Read(stream,buffer,token);
        Interlocked.Add(ref receivedBytes,count);
        return count;
    }
    public void Dispose() => client.Dispose();
}

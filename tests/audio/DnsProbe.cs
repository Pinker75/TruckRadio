using TruckRadio.Audio;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;

internal static class DnsProbe
{
    // Duplex fixture: all requests are discarded, only a local in-memory response
    // is read. No public or private network endpoint is actually contacted.
    sealed class HttpFixture : Stream
    {
        readonly MemoryStream response = new(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 3\r\nConnection: close\r\n\r\nabc"));
        public override bool CanRead=>true;
        public override bool CanWrite=>true;
        public override bool CanSeek=>false;
        public override long Length=>throw new NotSupportedException();
        public override long Position { get=>throw new NotSupportedException();set=>throw new NotSupportedException(); }
        public override int Read(byte[] buffer,int offset,int count)=>response.Read(buffer,offset,count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default)=>response.ReadAsync(buffer,token);
        public override void Write(byte[] buffer,int offset,int count) { }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken token=default)=>ValueTask.CompletedTask;
        public override void Flush() { }
        public override long Seek(long o,SeekOrigin s)=>throw new NotSupportedException();
        public override void SetLength(long length)=>throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if(disposing) response.Dispose();base.Dispose(disposing); }
    }
    public static async Task<object> Run()
    {
        int resolves=0,dials=0;
        string? dialed=null;
        using var http=new ControlledHttp(null,
            (_,_)=>Task.FromResult(new[] { IPAddress.Parse(++resolves==1?"8.8.8.8":"127.0.0.1") }),
            (address,_,_)=>{dials++;dialed=address.ToString();return Task.FromResult<Stream>(new HttpFixture());});
        byte[] bytes=await http.Bytes(new Uri("http://radio.test/first"),10,CancellationToken.None);
        Checks.Assert(Encoding.ASCII.GetString(bytes)=="abc" && dialed=="8.8.8.8" && dials==1,"Numeric endpoint not pinned");
        bool rebindingBlocked=false;
        try { await http.Bytes(new Uri("http://radio.test/second"),10,CancellationToken.None); }
        catch(HttpRequestException) { rebindingBlocked=true; }
        Checks.Assert(rebindingBlocked && resolves==2 && dials==1,"Rebinding dial occurred");
        int mixedDials=0;
        using var mixed=new ControlledHttp(null,(_,_)=>Task.FromResult(new[] {IPAddress.Parse("8.8.8.8"),IPAddress.Parse("192.168.1.2")}),
            (_,_,_)=>{mixedDials++;return Task.FromResult<Stream>(new HttpFixture());});
        bool mixedBlocked=false;
        try { await mixed.Bytes(new Uri("http://mixed.test/"),10,CancellationToken.None); }
        catch(HttpRequestException) { mixedBlocked=true; }
        Checks.Assert(mixedBlocked && mixedDials==0,"Mixed DNS address list admitted");
        return new { numericEndpointPinned=true, rebindingBlocked, mixedBlocked, externalConnections=0, successfulSyntheticDials=dials };
    }
}

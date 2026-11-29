using System.Text;

namespace TruckRadio.Audio;

public sealed class StreamFormatException(string code):Exception("Stream format could not be selected safely")
{
    public string Code {get;}=code;
}

internal static class StreamFormatDetector
{
    internal static string? Detect(ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length<4)return null;
        if(bytes[..4].SequenceEqual("OggS"u8))throw new StreamFormatException("UNSUPPORTED_OGG");
        if(bytes[..4].SequenceEqual("fLaC"u8))throw new StreamFormatException("UNSUPPORTED_FLAC");
        string head=Encoding.ASCII.GetString(bytes[..Math.Min(bytes.Length,128)]).TrimStart();
        if(head.StartsWith("<!doctype",StringComparison.OrdinalIgnoreCase)||head.StartsWith("<html",StringComparison.OrdinalIgnoreCase))throw new StreamFormatException("NOT_AUDIO_HTML");
        if(bytes.Length>=8&&(bytes.Slice(4,4).SequenceEqual("ftyp"u8)||bytes.Slice(4,4).SequenceEqual("moov"u8)||bytes.Slice(4,4).SequenceEqual("styp"u8)))return "mp4";
        for(int i=0;i<Math.Min(bytes.Length-376,188);i++)if(bytes[i]==0x47&&bytes[i+188]==0x47&&bytes[i+376]==0x47)return "ts";
        int start=0;
        if(bytes.Length>=10&&bytes[..3].SequenceEqual("ID3"u8)) {
            if((bytes[6]|bytes[7]|bytes[8]|bytes[9])>=128)throw new StreamFormatException("INVALID_ID3");
            start=10+(bytes[6]<<21)+(bytes[7]<<14)+(bytes[8]<<7)+bytes[9];
            if(start>32768)throw new StreamFormatException("FORMAT_PREFIX_LIMIT");
        }
        for(int i=start;i+7<bytes.Length;i++) {
            if(bytes[i]!=255)continue;
            if((bytes[i+1]&0xf6)==0xf0&&(bytes[i+2]>>2&15)<13) {
                int size=((bytes[i+3]&3)<<11)|(bytes[i+4]<<3)|(bytes[i+5]>>5);
                if(size>=7&&i+size+1<bytes.Length&&bytes[i+size]==255&&(bytes[i+size+1]&0xf6)==0xf0)return "aac";
            }
            if((bytes[i+1]&0xe0)!=0xe0||(bytes[i+1]&6)!=2)continue;
            int version=(bytes[i+1]>>3)&3,index=bytes[i+2]>>4,rateIndex=(bytes[i+2]>>2)&3;
            if(version==1||index is 0 or 15||rateIndex==3)continue;
            int[] rates=[44100,48000,32000];
            int[] bitrate=version==3?[0,32,40,48,56,64,80,96,112,128,160,192,224,256,320]:[0,8,16,24,32,40,48,56,64,80,96,112,128,144,160];
            int rate=rates[rateIndex]/(version==3?1:version==2?2:4);
            int frame=(version==3?144:72)*bitrate[index]*1000/rate+((bytes[i+2]>>1)&1);
            if(i+frame+2<bytes.Length&&bytes[i+frame]==255&&(bytes[i+frame+1]&0xfe)==(bytes[i+1]&0xfe))return "mpga";
        }
        return null;
    }
    internal static string Demux(AudioFormat format)=>format switch {
        AudioFormat.Mp3=>"mpga",AudioFormat.Aac=>"aac",AudioFormat.HlsTransportStream=>"ts",AudioFormat.HlsFragmentedMp4=>"mp4",_=>throw new StreamFormatException("FORMAT_UNKNOWN")
    };
}

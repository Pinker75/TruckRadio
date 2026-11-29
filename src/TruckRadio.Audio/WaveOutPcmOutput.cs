using System.Runtime.InteropServices;

namespace TruckRadio.Audio;

public sealed record WaveOutStatus(uint DeviceId,long SubmittedBuffers,long CompletedBuffers,long ResetReturnedBuffers,
    long SubmittedFrames,int PendingBuffers,int MaximumPendingBuffers,bool Closed);

/// <summary>Windows shared waveform output. Never calls a system/session volume or routing setter.</summary>
public sealed class WaveOutPcmOutput : IBufferedPcmOutput
{
    [StructLayout(LayoutKind.Sequential,Pack=2)]
    private struct Format {public ushort Tag,Channels;public uint SamplesPerSecond,BytesPerSecond;public ushort Alignment,Bits,Extra;}
    [StructLayout(LayoutKind.Sequential)]
    private struct Header {public IntPtr Data;public uint Length,Recorded;public UIntPtr User;public uint Flags,Loops;public IntPtr Next;public UIntPtr Reserved;}
    private sealed record Buffer(IntPtr Header,IntPtr Samples) {public bool Prepared,Submitted;}
    private readonly object gate=new();
    private readonly List<Buffer> pending=new(20);
    private static readonly uint headerSize=(uint)Marshal.SizeOf<Header>();
    private IntPtr handle;
    private uint deviceId;
    private long submitted,completed,resetReturned,frames;
    private int maximum;
    public WaveOutPcmOutput()
    {
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)throw new PlatformNotSupportedException("Windows x64 required");
        if(headerSize!=48||Marshal.OffsetOf<Header>(nameof(Header.Flags)).ToInt32()!=24||Marshal.SizeOf<Format>()!=18)
            throw new InvalidOperationException("Unexpected waveform ABI");
        var format=new Format {Tag=1,Channels=2,SamplesPerSecond=48000,BytesPerSecond=192000,Alignment=4,Bits=16,Extra=0};
        Check(waveOutOpen(out handle,uint.MaxValue,ref format,UIntPtr.Zero,UIntPtr.Zero,0),"open");
        var result=waveOutGetID(handle,out deviceId);
        if(result!=0){waveOutClose(handle);handle=IntPtr.Zero;Check(result,"device identity");}
    }
    public WaveOutStatus Status {get {lock(gate){Reap(false);return new(deviceId,submitted,completed,resetReturned,frames,pending.Count,maximum,handle==IntPtr.Zero);}}}
    public bool CanWrite {get {lock(gate){ObjectDisposedException.ThrowIf(handle==IntPtr.Zero,this);Reap(false);return pending.Count<20;}}}
    public void Write(ReadOnlySpan<float> samples)
    {
        if(samples.Length==0)return;
        if((samples.Length&1)!=0||samples.Length>9600)throw new ArgumentException("Bounded stereo PCM required");
        lock(gate) {
            ObjectDisposedException.ThrowIf(handle==IntPtr.Zero,this);Reap(false);
            if(pending.Count>=20) {Reset();throw new InvalidOperationException("Output queue limit");}
            var shorts=new short[samples.Length];
            for(int i=0;i<samples.Length;i++) {
                if(!float.IsFinite(samples[i]))throw new ArgumentException("Nonfinite PCM");
                shorts[i]=(short)Math.Round(Math.Clamp(samples[i],-1,1)*32767);
            }
            var data=Marshal.AllocHGlobal(shorts.Length*2);IntPtr header=IntPtr.Zero;Buffer? buffer=null;
            try {
                header=Marshal.AllocHGlobal((int)headerSize);buffer=new(header,data);pending.Add(buffer);
                Marshal.Copy(shorts,0,data,shorts.Length);
                Marshal.StructureToPtr(new Header {Data=data,Length=(uint)shorts.Length*2},header,false);
                Check(waveOutPrepareHeader(handle,header,headerSize),"prepare");
                buffer.Prepared=true;
                Check(waveOutWrite(handle,header,headerSize),"write");
                buffer.Submitted=true;submitted++;frames+=samples.Length/2;maximum=Math.Max(maximum,pending.Count);
            }
            catch {
                // Keep tracked memory if the driver still owns a prepared header. Never free it early.
                if(buffer is null||!buffer.Prepared) {
                    if(buffer is not null)pending.Remove(buffer);
                    if(header!=IntPtr.Zero)Marshal.FreeHGlobal(header);Marshal.FreeHGlobal(data);
                }
                throw;
            }
        }
    }
    private void Reap(bool reset)
    {
        if(handle==IntPtr.Zero)return;
        for(int i=pending.Count-1;i>=0;i--) {
            var buffer=pending[i];
            if(buffer.Submitted&&(Marshal.ReadInt32(buffer.Header,24)&1)==0)continue; // WHDR_DONE
            Check(waveOutUnprepareHeader(handle,buffer.Header,headerSize),"unprepare");
            Marshal.FreeHGlobal(buffer.Header);Marshal.FreeHGlobal(buffer.Samples);pending.RemoveAt(i);
            if(buffer.Submitted){if(reset)resetReturned++;else completed++;}
        }
    }
    public void Reset()
    {
        lock(gate) {
            if(handle==IntPtr.Zero)return;
            Reap(false);Check(waveOutReset(handle),"reset");Reap(true);
            if(pending.Count!=0)throw new InvalidOperationException("Driver retained output buffers after reset");
        }
    }
    public void Dispose()
    {
        lock(gate) {if(handle==IntPtr.Zero)return;Reset();Check(waveOutClose(handle),"close");handle=IntPtr.Zero;}
    }
    private static void Check(uint result,string operation) {if(result!=0)throw new WaveOutputException(result,operation);}
    [DllImport("winmm.dll")]private static extern uint waveOutOpen(out IntPtr handle,uint device,ref Format format,UIntPtr callback,UIntPtr instance,uint flags);
    [DllImport("winmm.dll")]private static extern uint waveOutGetID(IntPtr handle,out uint device);
    [DllImport("winmm.dll")]private static extern uint waveOutPrepareHeader(IntPtr handle,IntPtr header,uint size);
    [DllImport("winmm.dll")]private static extern uint waveOutWrite(IntPtr handle,IntPtr header,uint size);
    [DllImport("winmm.dll")]private static extern uint waveOutUnprepareHeader(IntPtr handle,IntPtr header,uint size);
    [DllImport("winmm.dll")]private static extern uint waveOutReset(IntPtr handle);
    [DllImport("winmm.dll")]private static extern uint waveOutClose(IntPtr handle);
}

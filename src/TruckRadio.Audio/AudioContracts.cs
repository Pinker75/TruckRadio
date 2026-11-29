using TruckRadio.Application;

namespace TruckRadio.Audio;

public enum AudioFormat { Mp3, Aac, HlsTransportStream, HlsFragmentedMp4, Auto }
public sealed record AudioSource(Uri Address, AudioFormat Format, AudioFormat? VerifiedFormat = null);
public sealed record PcmSnapshot(long Generation,long Frames,long NonzeroSamples,long Callbacks,
    double FirstPcmMilliseconds,double LastPcmMilliseconds,double MaxGapMilliseconds,double FrequencyHz);
public sealed record AudioStatus(long LatestGeneration,long? ActiveGeneration,long IgnoredCallbacks,
    long StartedSessions,long RetiredSessions,int PendingFeedback,bool ReceptionDeferredToMixer);

public interface IAudioPlayer : IAsyncDisposable
{
    Task ApplyAsync(AudioAction action);
    Task FlushAsync();
    IReadOnlyList<AudioFeedback> DrainFeedback();
    AudioStatus Status { get; }
    PcmSnapshot? Capture { get; }
}

public interface IBatchedAudioPlayer : IAudioPlayer
{
    Task ApplyBatchAsync(IReadOnlyList<AudioAction> actions);
}

internal delegate void PcmTap(long generation,ReadOnlySpan<short> samples);

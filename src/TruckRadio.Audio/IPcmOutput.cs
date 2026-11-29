namespace TruckRadio.Audio;

/// <summary>Explicit opt-in physical output. Default mixer construction remains capture-only.</summary>
public interface IPcmOutput : IDisposable
{
    void Write(ReadOnlySpan<float> stereoSamples);
    void Reset();
}

/// <summary>Optional nonblocking capacity probe for the single audio renderer.</summary>
public interface IBufferedPcmOutput : IPcmOutput
{
    bool CanWrite { get; }
}

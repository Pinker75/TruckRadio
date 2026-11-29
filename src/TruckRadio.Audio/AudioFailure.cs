using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;

namespace TruckRadio.Audio;

/// <summary>Safe diagnostics: no exception messages, URLs, media names, or source-file paths.</summary>
public sealed record AudioCause(string Type, int HResult);
public sealed record AudioFailure(long Generation, string Stage, string Code, string? ExceptionType, int? HResult, string[] Stack, AudioCause[] Causes)
{
    public string? TransportPhase { get; init; }
    public long? ReceivedBytes { get; init; }
    public static AudioFailure Capture(long generation, string stage, Exception? exception = null, string? code = null)
    {
        var chain = new List<Exception>();
        for (var cause = exception; cause is not null && chain.Count < 5; cause = cause.InnerException) chain.Add(cause);
        var underlying = chain.LastOrDefault();
        code ??= underlying switch {
            StreamFormatException format => format.Code,
            OutputStalledException => "OUTPUT_STALLED",
            WaveOutputException wave => "MMRESULT_" + wave.Result,
            HttpRequestException http when http.StatusCode is { } status => "HTTP_" + (int)status,
            SocketException socket => "SOCKET_" + (int)socket.SocketErrorCode,
            DllNotFoundException => "NATIVE_DLL_MISSING",
            BadImageFormatException => "NATIVE_DLL_INCOMPATIBLE",
            _ => underlying?.GetType().Name ?? "DECODER_NO_PCM"
        };
        var frames = chain.SelectMany(cause => new StackTrace(cause, false).GetFrames());
        return new(generation, stage, code, exception?.GetType().FullName, exception?.HResult,
            frames.Take(16).Select(f => { var method = f.GetMethod(); return method?.DeclaringType?.FullName + "." + method?.Name; }).ToArray(),
            chain.Select(cause => new AudioCause(cause.GetType().FullName??cause.GetType().Name,cause.HResult)).ToArray());
    }
}
public interface IAudioDiagnosticSource { AudioFailure? LastFailure { get; } }
public sealed class OutputStalledException() : TimeoutException("Output queue made no capacity available within one second");
public sealed class AudioOperationException(AudioFailure failure, Exception inner) : Exception("Audio operation failed: " + failure.Stage, inner)
{
    public AudioFailure Failure { get; } = failure;
}
public sealed class WaveOutputException(uint result, string operation) : Exception($"Wave output {operation} failed (MMRESULT {result})")
{
    public uint Result { get; } = result;
    public string Operation { get; } = operation;
}

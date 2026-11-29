// Reception control values adapted from ETS2 Local Radio, main.js setWhitenoise,
// commit 58596d4dcc2eca65694ece5cd22300f18f3d8cda. MPL-2.0; see LICENSE.md.
namespace TruckRadio.Domain;

public sealed record ReceptionLevels(double NoiseVolume, double PlayerVolume, int PlayerFadeMilliseconds,
    double StereoWidth = 1, double Deterioration = 0, double? PlayerGain = null);

/// <summary>Pure control values, not audio playback. Random sample is supplied for reproducible replay.</summary>
public static class ReceptionCalculator
{
    public static double Signal(double q)
    {
        if (!double.IsFinite(q) || q < 0) throw new ArgumentOutOfRangeException(nameof(q));
        return 1-Deterioration(q);
    }
    private static double Deterioration(double q)=>Math.Clamp(Math.Pow(q,2)-.15,0,1);
    public static ReceptionLevels Evaluate(double q, double volume, double previousPlayerVolume,
        double randomSample, bool noiseEnabled = true)
    {
        if (!double.IsFinite(q) || q < 0) throw new ArgumentOutOfRangeException(nameof(q));
        Unit(volume, nameof(volume));
        Unit(previousPlayerVolume, nameof(previousPlayerVolume));
        Unit(randomSample, nameof(randomSample));
        if (randomSample == 1) throw new ArgumentOutOfRangeException(nameof(randomSample));
        if (!noiseEnabled) return new(0, previousPlayerVolume, 0);
        // Normalized geographic static, independent of master volume, including mute.
        // Overflow of q squared deliberately clamps to complete reception loss.
        var deterioration = Deterioration(q);
        var width = 1 - Smooth((deterioration - 0.05) / 0.15);
        var (floor, ceiling) = deterioration switch {
            <= 0.20 => (1.0, 1.0),
            < 0.40 => (Blend(1, 0.65, deterioration, 0.20, 0.40), Blend(1, 0.85, deterioration, 0.20, 0.40)),
            < 0.60 => (Blend(0.65, 0.20, deterioration, 0.40, 0.60), Blend(0.85, 0.55, deterioration, 0.40, 0.60)),
            < 0.80 => (Blend(0.20, 0, deterioration, 0.60, 0.80), Blend(0.55, 0.15, deterioration, 0.60, 0.80)),
            < 0.90 => (0.0, Blend(0.15, 0, deterioration, 0.80, 0.90)),
            _ => (0.0, 0.0)
        };
        // Deep fades become common near the edge; occasional shallow fades leave
        // weak fragments of the station. Targets never accumulate a random walk.
        var variation = Math.Pow(Math.Max(0, (randomSample - 0.25) / 0.75), 2);
        var gain = floor + (ceiling - floor) * variation;
        int milliseconds = deterioration is > 0.20 and < 0.90 ? 700 + (int)(1000 * randomSample) : 1000;
        return new(deterioration * volume, gain * volume, milliseconds, width, deterioration, gain);
    }

    private static double Smooth(double value) { var t = Math.Clamp(value, 0, 1); return t * t * (3 - 2 * t); }
    private static double Blend(double from, double to, double value, double start, double end)
        => from + (to - from) * Smooth((value - start) / (end - start));

    private static void Unit(double value, string name)
    {
        if (!double.IsFinite(value) || value < 0 || value > 1) throw new ArgumentOutOfRangeException(name);
    }
}

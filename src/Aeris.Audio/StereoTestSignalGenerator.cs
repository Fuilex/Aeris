namespace Aeris.Audio;

public readonly record struct StereoVerificationResult(
    double LeftRms,
    double RightRms,
    double LeftDominantHz,
    double RightDominantHz,
    bool ChannelsDistinctAndBalanced);

/// <summary>
/// Generates local deterministic L/R stereo test signals (equal amplitude, distinct frequencies:
/// Left = 440 Hz, Right = 660 Hz) and verifies channel separation without clipping (W11 / Section 8).
/// </summary>
public static class StereoTestSignalGenerator
{
    public const double DefaultLeftHz = 440.0;
    public const double DefaultRightHz = 660.0;

    public static float[] GenerateInterleavedStereo(
        int sampleRate,
        double durationSeconds,
        double leftHz = DefaultLeftHz,
        double rightHz = DefaultRightHz,
        float amplitude = 0.35f)
    {
        int frames = (int)Math.Max(1, Math.Round(sampleRate * durationSeconds));
        var buffer = new float[frames * 2];
        float amp = Math.Clamp(amplitude, 0.01f, 0.95f);

        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / sampleRate;
            buffer[i * 2] = amp * (float)Math.Sin(2.0 * Math.PI * leftHz * t);
            buffer[i * 2 + 1] = amp * (float)Math.Sin(2.0 * Math.PI * rightHz * t);
        }
        return buffer;
    }

    public static StereoVerificationResult AnalyzeInterleavedStereo(ReadOnlySpan<float> interleaved, int sampleRate)
    {
        int frames = interleaved.Length / 2;
        if (frames < 16)
            return new StereoVerificationResult(0, 0, 0, 0, false);

        double lSq = 0, rSq = 0;
        int lZeroCross = 0, rZeroCross = 0;
        for (int i = 0; i < frames; i++)
        {
            float l = interleaved[i * 2];
            float r = interleaved[i * 2 + 1];
            lSq += l * l;
            rSq += r * r;
            if (i > 0)
            {
                if (interleaved[(i - 1) * 2] <= 0 && l > 0) lZeroCross++;
                if (interleaved[(i - 1) * 2 + 1] <= 0 && r > 0) rZeroCross++;
            }
        }

        double durationSec = (double)frames / sampleRate;
        double lRms = Math.Sqrt(lSq / frames);
        double rRms = Math.Sqrt(rSq / frames);
        double lHz = lZeroCross / durationSec;
        double rHz = rZeroCross / durationSec;

        bool balanced = lRms > 0.05 && rRms > 0.05 && Math.Abs(lRms - rRms) < 0.02;
        bool distinct = Math.Abs(lHz - rHz) >= 100.0;
        return new StereoVerificationResult(lRms, rRms, lHz, rHz, balanced && distinct);
    }
}

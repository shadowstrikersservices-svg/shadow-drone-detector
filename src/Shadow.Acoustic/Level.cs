namespace Shadow.Acoustic;

internal static class Level
{
    public static float RmsDbfs(ReadOnlySpan<float> samples)
    {
        if (samples.Length == 0)
            return -120f;

        double sum = 0;
        for (int i = 0; i < samples.Length; i++)
            sum += (double)samples[i] * samples[i];

        return ToDbfs(Math.Sqrt(sum / samples.Length));
    }

    public static float PeakDbfs(ReadOnlySpan<float> samples)
    {
        float peak = 0;
        for (int i = 0; i < samples.Length; i++)
            peak = Math.Max(peak, Math.Abs(samples[i]));

        return ToDbfs(peak);
    }

    private static float ToDbfs(double amplitude)
    {
        if (amplitude < 1e-6)
            return -120f;

        return (float)(20 * Math.Log10(amplitude));
    }
}

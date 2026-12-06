namespace Shadow.Acoustic;

internal static class PulseSynth
{
    public const double DurationSeconds = 0.025;
    public const float Peak = 0.9f;

    public static float[] Create(int sampleRate)
    {
        int count = Math.Max(2, (int)Math.Round(sampleRate * DurationSeconds));
        var pulse = new float[count];
        const double f0 = 1000;
        const double f1 = 4000;
        for (int i = 0; i < count; i++)
        {
            double t = (double)i / sampleRate;
            double phase = 2 * Math.PI * (f0 * t + (f1 - f0) * t * t / (2 * DurationSeconds));
            double window = 0.5 * (1 - Math.Cos(2 * Math.PI * i / (count - 1)));
            pulse[i] = (float)(Peak * window * Math.Sin(phase));
        }

        return pulse;
    }
}

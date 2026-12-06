namespace Shadow.Acoustic;

internal static class Correlation
{
    public static int BestDelay(
        ReadOnlySpan<float> mic,
        ReadOnlySpan<float> loopback,
        int maxLag,
        int minOverlap,
        out float normalized,
        out float gain)
    {
        normalized = 0;
        gain = 0;
        int bestLag = 0;
        float bestAbs = 0;
        var found = false;

        for (int lag = 0; lag <= maxLag; lag++)
        {
            int overlap = Math.Min(mic.Length - lag, loopback.Length);
            if (overlap < minOverlap)
                continue;

            double dot = 0;
            double energyMic = 0;
            double energyLoop = 0;
            for (int k = 0; k < overlap; k++)
            {
                double m = mic[lag + k];
                double l = loopback[k];
                dot += m * l;
                energyMic += m * m;
                energyLoop += l * l;
            }

            if (energyLoop < 1e-8 || energyMic < 1e-8)
                continue;

            float score = (float)(dot / Math.Sqrt(energyMic * energyLoop));
            if (!found || Math.Abs(score) > bestAbs)
            {
                found = true;
                bestAbs = Math.Abs(score);
                bestLag = lag;
                normalized = score;
                gain = (float)(dot / energyLoop);
            }
        }

        return bestLag;
    }

    public static int FindPattern(ReadOnlySpan<float> signal, ReadOnlySpan<float> pattern, out float normalized)
    {
        normalized = 0;
        if (pattern.Length == 0 || signal.Length < pattern.Length)
            return 0;

        double energyPattern = 0;
        for (int i = 0; i < pattern.Length; i++)
            energyPattern += (double)pattern[i] * pattern[i];

        if (energyPattern < 1e-10)
            return 0;

        int bestLag = 0;
        float best = float.NegativeInfinity;
        int maxLag = signal.Length - pattern.Length;
        for (int lag = 0; lag <= maxLag; lag++)
        {
            double dot = 0;
            double energySignal = 0;
            for (int k = 0; k < pattern.Length; k++)
            {
                double s = signal[lag + k];
                dot += s * pattern[k];
                energySignal += s * s;
            }

            if (energySignal < 1e-10)
                continue;

            float score = (float)(dot / Math.Sqrt(energySignal * energyPattern));
            if (score > best)
            {
                best = score;
                bestLag = lag;
                normalized = score;
            }
        }

        if (float.IsNegativeInfinity(best))
            normalized = 0;

        return bestLag;
    }
}

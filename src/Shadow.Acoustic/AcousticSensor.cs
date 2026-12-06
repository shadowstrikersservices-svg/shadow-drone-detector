namespace Shadow.Acoustic;

public sealed class AcousticSensor
{
    public const int SampleRate = 48000;
    public const double SpeedOfSound = 343;

    /// <summary>
    /// Mic window after the chirp starts. A 1.5 s record can hold a coarse echo out to about 250 m.
    /// </summary>
    public const int ProbeRecordMilliseconds = 1500;

    private const float ListenMatchThreshold = 0.45f;

    /// <summary>
    /// 0 is strict, 1 is open. The mic jack gain is left alone. Mid is the same echo floor as before.
    /// </summary>
    public double EchoSensitivity { get; set; } = 0.55;

    public float EchoMatchFloor =>
        (float)(0.85 - Math.Clamp(EchoSensitivity, 0, 1) * 0.64);

    /// <summary>
    /// Slider position for a chirp every 3 seconds. 0 is 6.0 s, 1 is 1.6 s.
    /// </summary>
    public const double DefaultPingSpeed = (6000d - 3000d) / 4400d;

    public static TimeSpan PingInterval(double speed)
    {
        double span = Math.Clamp(speed, 0, 1);
        return TimeSpan.FromMilliseconds(6000 - span * 4400);
    }

    public static int SweepMilliseconds(double speed)
    {
        double span = Math.Clamp(speed, 0, 1);
        return (int)Math.Round(7000 - span * 5400);
    }
    private const int MaxDirectPathMs = 5;
    private const int GuardMs = 2;
    private const int MaxLoopbackLagMs = 80;
    private const int MinOverlapSamples = 480;

    public float[] CreatePulse() => PulseSynth.Create(SampleRate);

    /// <summary>
    /// Builds a loopback buffer from the pulse that was played, lined up with the mic's
    /// direct hit. Used when the OS does not give a speaker tap. Echo delay is then the
    /// time after that direct hit.
    /// </summary>
    public float[] PlaybackLoopback(ReadOnlySpan<float> mic, ReadOnlySpan<float> pulse)
    {
        var loopback = new float[mic.Length];
        if (pulse.Length == 0 || mic.Length < pulse.Length)
            return loopback;

        int maxLatency = SampleRate * 150 / 1000;
        int searchLength = Math.Min(mic.Length, maxLatency + pulse.Length);
        int onset = Correlation.FindPattern(mic[..searchLength], pulse, out float score);
        if (score < 0.35f)
            onset = 0;

        int count = Math.Min(pulse.Length, loopback.Length - onset);
        if (count > 0)
            pulse[..count].CopyTo(loopback.AsSpan(onset));

        return loopback;
    }

    public AcousticReturn ProcessListen(ReadOnlySpan<float> mic, ReadOnlySpan<float> loopback)
    {
        var residual = mic.ToArray();
        var ignored = false;
        if (mic.Length > MinOverlapSamples && loopback.Length > MinOverlapSamples)
        {
            int maxLag = Math.Min(SampleRate * MaxLoopbackLagMs / 1000, mic.Length - MinOverlapSamples);
            if (maxLag < 0)
                maxLag = 0;

            int lag = Correlation.BestDelay(mic, loopback, maxLag, MinOverlapSamples, out float score, out float gain);
            if (Math.Abs(score) >= ListenMatchThreshold && Math.Abs(gain) <= 20f)
            {
                int overlap = Math.Min(mic.Length - lag, loopback.Length);
                for (int k = 0; k < overlap; k++)
                    residual[lag + k] -= gain * loopback[k];
                ignored = true;
            }
        }

        return new AcousticReturn
        {
            Timestamp = DateTimeOffset.UtcNow,
            Mode = AcousticMode.Listen,
            Residual = residual,
            ResidualLevelDbfs = Level.RmsDbfs(residual),
            SpeakerPulseIgnored = ignored,
            ReturnAcknowledged = true
        };
    }

    public AcousticReturn ProcessProbe(ReadOnlySpan<float> mic, ReadOnlySpan<float> loopback, ReadOnlySpan<float> pulse)
    {
        var residual = mic.ToArray();
        int onset = Correlation.FindPattern(loopback, pulse, out float pulseScore);
        float echoFloor = EchoMatchFloor;
        float pulseFloor = Math.Max(echoFloor, 0.30f);
        if (pulse.Length == 0 || pulseScore < pulseFloor)
        {
            return new AcousticReturn
            {
                Timestamp = DateTimeOffset.UtcNow,
                Mode = AcousticMode.Probe,
                Residual = residual,
                ResidualLevelDbfs = Level.RmsDbfs(residual),
                SpeakerPulseIgnored = false,
                ReturnAcknowledged = true,
                EchoDetected = false
            };
        }

        int blankEnd = Math.Min(
            residual.Length,
            onset + SampleRate * MaxDirectPathMs / 1000 + pulse.Length + SampleRate * GuardMs / 1000);
        for (int i = Math.Max(0, onset); i < blankEnd; i++)
            residual[i] = 0;

        var echoDetected = false;
        double? echoDelayMs = null;
        double? echoLevelDbfs = null;
        double? rangeMeters = null;
        int searchStart = blankEnd;
        int searchEnd = residual.Length - pulse.Length;
        if (searchStart <= searchEnd)
        {
            var tail = residual.AsSpan(searchStart);
            int relative = Correlation.FindPattern(tail, pulse, out float echoScore);
            int echoIndex = searchStart + relative;
            if (echoScore >= echoFloor)
            {
                var window = residual.AsSpan(echoIndex, pulse.Length);
                float peak = 0;
                for (int i = 0; i < window.Length; i++)
                    peak = Math.Max(peak, Math.Abs(window[i]));

                if (peak > PeakFloor)
                {
                    echoDetected = true;
                    echoDelayMs = (echoIndex - onset) * 1000.0 / SampleRate;
                    echoLevelDbfs = Level.PeakDbfs(window);
                    rangeMeters = echoDelayMs.Value / 1000.0 * SpeedOfSound / 2.0;
                }
            }
        }

        return new AcousticReturn
        {
            Timestamp = DateTimeOffset.UtcNow,
            Mode = AcousticMode.Probe,
            Residual = residual,
            ResidualLevelDbfs = Level.RmsDbfs(residual),
            SpeakerPulseIgnored = true,
            ReturnAcknowledged = true,
            EchoDelayMs = echoDelayMs,
            EchoLevelDbfs = echoLevelDbfs,
            EchoDetected = echoDetected,
            RangeMeters = rangeMeters
        };
    }

    private float PeakFloor
    {
        get
        {
            double open = Math.Clamp(EchoSensitivity, 0, 1);
            return (float)(0.0016 * Math.Pow(10, -open * 2.2));
        }
    }
}

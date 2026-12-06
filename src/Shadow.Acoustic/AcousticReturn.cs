namespace Shadow.Acoustic;

/// <summary>
/// Mic data after speaker rejection. The direct speaker path is never a contact.
/// <see cref="ReturnAcknowledged"/> means this buffer was handed back, including when it is quiet.
/// </summary>
public sealed record AcousticReturn
{
    public required DateTimeOffset Timestamp { get; init; }
    public required AcousticMode Mode { get; init; }
    public required float[] Residual { get; init; }
    public required float ResidualLevelDbfs { get; init; }
    public required bool SpeakerPulseIgnored { get; init; }
    public required bool ReturnAcknowledged { get; init; }
    public double? EchoDelayMs { get; init; }
    public double? EchoLevelDbfs { get; init; }
    public bool EchoDetected { get; init; }
    public double? RangeMeters { get; init; }
}

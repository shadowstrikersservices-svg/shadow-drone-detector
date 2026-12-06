using Shadow.Acoustic;
using Xunit;

namespace Shadow.Acoustic.Tests;

public class NewestPipelineTests
{
    private readonly AcousticSensor _sensor = new();

    [Fact]
    public void ChirpIsLoudEnoughForALongRecord()
    {
        var pulse = _sensor.CreatePulse();
        float peak = 0;
        for (int i = 0; i < pulse.Length; i++)
            peak = Math.Max(peak, Math.Abs(pulse[i]));

        Assert.InRange(pulse.Length / (double)AcousticSensor.SampleRate, 0.024, 0.026);
        Assert.InRange(peak, 0.85f, 0.91f);
        Assert.Equal(1500, AcousticSensor.ProbeRecordMilliseconds);
        Assert.Equal(18_000, AirframeSketch.RevolutionMilliseconds);
    }

    [Fact]
    public void FarEchoKeepsTheDroneRadioAndHidesNeighborhoodWifi()
    {
        var pulse = _sensor.CreatePulse();
        int length = AcousticSensor.SampleRate * AcousticSensor.ProbeRecordMilliseconds / 1000;
        int onset = 2000;
        const double plantedMeters = 180;
        int echoDelay = (int)Math.Round(plantedMeters * 2 / AcousticSensor.SpeedOfSound * AcousticSensor.SampleRate);
        var mic = new float[length];
        var loopback = new float[length];
        Add(loopback, pulse, onset, 1f);
        Add(mic, pulse, onset + Ms(1), 0.8f);
        Add(mic, pulse, onset + echoDelay, 0.2f);

        var result = _sensor.ProcessProbe(mic, loopback, pulse);

        Assert.True(result.SpeakerPulseIgnored);
        Assert.True(result.ReturnAcknowledged);
        Assert.True(result.EchoDetected);
        Assert.InRange(result.RangeMeters!.Value, 178, 182);
        int direct = onset + Ms(1);
        for (int i = 0; i < pulse.Length; i++)
            Assert.Equal(0f, result.Residual[direct + i]);

        var listed = NetshNetworks.Parse(
            """
            SSID 1 : NETGEAR
                BSSID 1                 : 11:22:33:44:55:66
                     Signal             : 90%
            SSID 2 : Free WiFi
                BSSID 1                 : aa:bb:cc:dd:ee:ff
                     Signal             : 70%
            SSID 3 : DJI-Mavic3-ABCD
                BSSID 1                 : 60:60:1f:10:20:30
                     Signal             : 40%
            """);

        var picture = DroneRadar.Select(result.EchoDetected, result.EchoLevelDbfs, result.RangeMeters, listed);
        var radio = Assert.Single(picture.Drones, drone => drone.Why == "drone access point");
        var echo = Assert.Single(picture.Drones, drone => drone.Why == "size from ping");
        Assert.Contains("DJI-Mavic3-ABCD", radio.ApId);
        Assert.False(radio.Pinned);
        Assert.Equal("large", echo.SizeClass);
        Assert.Equal(0.90, echo.WingspanMeters);
        Assert.Equal(144, picture.Cells.Length);
        Assert.True(CellRadius(echo) > CellRadius(radio));
        Assert.Equal(1, picture.HiddenWifi);
        Assert.Equal(1, picture.HiddenPortals);
        Assert.True(AirframeSketch.TopView(radio.Rotors).Count > 8);
    }

    [Fact]
    public void EchoWithoutADroneNameShowsTheCarriedPortalOnly()
    {
        var listed = NetshNetworks.Parse(
            """
            SSID 1 : Home
                BSSID 1                 : 11:22:33:44:55:66
                     Signal             : 80%
            SSID 2 : Starbucks WiFi
                BSSID 1                 : 10:00:00:00:00:01
                     Signal             : 55%
            """);

        var quiet = DroneRadar.Select(false, null, null, listed);
        Assert.Empty(quiet.Drones);

        var carried = DroneRadar.Select(true, -36, 12, listed);
        var drone = Assert.Single(carried.Drones);
        Assert.Equal("portal carried by drone", drone.Why);
        Assert.Equal(1, carried.HiddenWifi);
        Assert.Equal(0, carried.HiddenPortals);
    }

    [Fact]
    public void SchematicTurnsThroughAFullCircle()
    {
        var (halfX, halfY) = AirframeSketch.Turn(1f, 0f, 0.5);
        var (fullX, fullY) = AirframeSketch.Turn(1f, 0f, 1);
        Assert.InRange(halfX, -1.01f, -0.99f);
        Assert.InRange(halfY, -0.01f, 0.01f);
        Assert.InRange(fullX, 0.99f, 1.01f);
        Assert.InRange(fullY, -0.01f, 0.01f);
        Assert.True(AirframeSketch.TopView(6).Count > AirframeSketch.TopView(4).Count);
    }

    private static double CellRadius(DroneModel contact)
    {
        double dx = contact.CellColumn + 0.5 - RadarGrid.Size / 2.0;
        double dy = contact.CellRow + 0.5 - RadarGrid.Size / 2.0;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static void Add(float[] dest, float[] src, int at, float scale)
    {
        for (int i = 0; i < src.Length && at + i < dest.Length; i++)
            dest[at + i] += src[i] * scale;
    }

    private static int Ms(int ms) => AcousticSensor.SampleRate * ms / 1000;
}

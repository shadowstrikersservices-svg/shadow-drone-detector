using Shadow.Acoustic;
using Xunit;

namespace Shadow.Acoustic.Tests;

public class DroneRadarTests
{
    [Fact]
    public void HidesOrdinaryWifiAndPortalsWhenNothingIsAirborne()
    {
        var picture = DroneRadar.Select(false, null, null,
        [
            new AccessPoint("NETGEAR", "11:22:33:44:55:66", -40),
            new AccessPoint("Free WiFi", "aa:bb:cc:dd:ee:ff", -50)
        ]);

        Assert.Empty(picture.Drones);
        Assert.Equal(1, picture.HiddenWifi);
        Assert.Equal(1, picture.HiddenPortals);
    }

    [Fact]
    public void KeepsDroneAccessPointAndHidesTheRouter()
    {
        var picture = DroneRadar.Select(false, null, null,
        [
            new AccessPoint("DJI-Mavic3-ABCD", "60:60:1F:10:20:30", -35),
            new AccessPoint("Home", "11:22:33:44:55:66", -20)
        ]);

        var drone = Assert.Single(picture.Drones);
        Assert.Contains("DJI-Mavic3-ABCD", drone.ApId);
        Assert.Equal(1, picture.HiddenWifi);
        Assert.Equal(0, picture.HiddenPortals);
    }

    [Fact]
    public void ShowsPortalOnlyWhenThePingSaysADroneIsCarryingIt()
    {
        var hidden = DroneRadar.Select(false, null, null, [new AccessPoint("Starbucks WiFi", "10:00:00:00:00:01", -40)]);
        Assert.Empty(hidden.Drones);

        var carried = DroneRadar.Select(true, -36, 12, [new AccessPoint("Starbucks WiFi", "10:00:00:00:00:01", -40)]);
        var drone = Assert.Single(carried.Drones);
        Assert.Equal("portal carried by drone", drone.Why);
        Assert.Equal(0, carried.HiddenPortals);
        Assert.InRange(drone.WingspanMeters, 0.1, 1.2);
    }

    [Fact]
    public void UsesPingSizeWhenNoRadioIsVisible()
    {
        var picture = DroneRadar.Select(true, -20, 8, []);
        var drone = Assert.Single(picture.Drones);
        Assert.Equal("ping only", drone.ApId);
        Assert.Equal("size from ping", drone.Why);
        Assert.True(AirframeSketch.TopView(drone.Rotors).Count > 8);
    }
}

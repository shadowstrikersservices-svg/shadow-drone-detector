using Shadow.Acoustic;
using Xunit;

namespace Shadow.Acoustic.Tests;

public class VehicleRadarTests
{
    [Fact]
    public void MeshStaysOffUntilThePingSaysItIsOnADrone()
    {
        var node = new AccessPoint("Meshtastic-ab12", "c0:ff:ee:00:00:01", -69);
        var hidden = DroneRadar.Select(false, null, null, [node]);
        Assert.Empty(hidden.Drones);
        Assert.Equal(1, hidden.HiddenMesh);

        var carried = DroneRadar.Select(true, -36, 12, [node]);
        var mesh = Assert.Single(carried.Drones);
        Assert.Equal("drone-mesh", mesh.Kind);
        Assert.Equal("air", mesh.Domain);
        Assert.Equal("mesh node on drone", mesh.Why);
        Assert.True(mesh.Pinned);
        Assert.Equal(0, carried.HiddenMesh);
        Assert.Contains("M", AirframeSketch.Mark(mesh.Kind));
    }

    [Fact]
    public void ShowsBalloonPlaneJetLandSeaAndMilitary()
    {
        var picture = DroneRadar.Select(false, null, null,
        [
            new AccessPoint("Radiosonde-4", "10:00:00:00:00:11", -80),
            new AccessPoint("Cessna-172", "10:00:00:00:00:12", -75),
            new AccessPoint("F-16-Viper", "10:00:00:00:00:13", -70),
            new AccessPoint("HMMWV-4", "10:00:00:00:00:14", -60),
            new AccessPoint("Harbor boat", "10:00:00:00:00:15", -65),
            new AccessPoint("NETGEAR", "11:22:33:44:55:66", -30),
            new AccessPoint("Free WiFi", "aa:bb:cc:dd:ee:ff", -40)
        ]);

        Assert.Contains(picture.Drones, contact => contact.Kind == "weather-balloon" && contact.Domain == "air" && !contact.Military);
        Assert.Contains(picture.Drones, contact => contact.Kind == "airplane" && !contact.Military);
        var jet = Assert.Single(picture.Drones, contact => contact.Kind == "jet");
        Assert.True(jet.Military);
        Assert.Equal("air", jet.Domain);
        var truck = Assert.Single(picture.Drones, contact => contact.Kind == "land");
        Assert.True(truck.Military);
        Assert.Equal("land", truck.Domain);
        var boat = Assert.Single(picture.Drones, contact => contact.Kind == "sea");
        Assert.Equal("sea", boat.Domain);
        Assert.False(boat.Military);
        Assert.Equal(1, picture.HiddenWifi);
        Assert.Equal(1, picture.HiddenPortals);
        Assert.Equal(144, picture.Cells.Length);
        Assert.True(AirframeSketch.For("weather-balloon", 0).Count > 4);
        Assert.True(AirframeSketch.For("jet", 0).Count > 3);
        Assert.True(AirframeSketch.For("land", 0).Count > 4);
        Assert.True(AirframeSketch.For("sea", 0).Count >= 3);
    }

    [Fact]
    public void PinsADroneWhenTheRadioDistanceAgreesWithTheEcho()
    {
        var picture = DroneRadar.Select(true, -20, 180,
        [
            new AccessPoint("DJI-Mavic3-ABCD", "60:60:1F:10:20:30", -95)
        ]);

        var drone = Assert.Single(picture.Drones);
        Assert.True(drone.Pinned);
        Assert.Equal("drone", drone.Kind);
        Assert.InRange(CellRadius(drone), 3.2, 5.4);
        Assert.Equal(144, picture.Cells.Length);
        Assert.Contains(picture.Cells, score => score >= 1);
    }

    [Fact]
    public void SameRadioStaysOnTheSameCell()
    {
        var point = new AccessPoint("Cessna-172", "10:00:00:00:00:12", -75);
        var first = DroneRadar.Select(false, null, null, [point]);
        var second = DroneRadar.Select(false, null, null, [point]);
        Assert.Equal(first.Drones[0].CellColumn, second.Drones[0].CellColumn);
        Assert.Equal(first.Drones[0].CellRow, second.Drones[0].CellRow);
        Assert.InRange(RadarGrid.Lane(first.Drones[0].ApId), 0, 11);
    }

    [Fact]
    public void MeshRidesTheDroneCellWhenTheDroneOwnsTheEcho()
    {
        var picture = DroneRadar.Select(true, -20, 180,
        [
            new AccessPoint("DJI-Mavic3-ABCD", "60:60:1F:10:20:30", -95),
            new AccessPoint("Meshtastic-ab12", "c0:ff:ee:00:00:01", -40)
        ]);

        var drone = Assert.Single(picture.Drones, contact => contact.Kind == "drone");
        var mesh = Assert.Single(picture.Drones, contact => contact.Kind == "drone-mesh");
        Assert.True(drone.Pinned);
        Assert.True(mesh.Pinned);
        Assert.Equal(drone.CellColumn, mesh.CellColumn);
        Assert.Equal(drone.CellRow, mesh.CellRow);
        Assert.Equal("mesh node on drone", mesh.Why);
    }

    private static double CellRadius(DroneModel contact)
    {
        double dx = contact.CellColumn + 0.5 - RadarGrid.Size / 2.0;
        double dy = contact.CellRow + 0.5 - RadarGrid.Size / 2.0;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}

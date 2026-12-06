using System.Security.Cryptography;
using System.Text.Json;
using Shadow.Acoustic;
using Shadow.IdentifierNode;
using Xunit;

namespace Shadow.Acoustic.Tests;

public class IdentifierNodeTests
{
    [Fact]
    public void SampleCatalogCarriesExactIdentifierReadings()
    {
        var root = RepoRoot();
        var document = IdentifierStore.ReadCatalog(Path.Combine(root, "identifiers", "catalog.json"));
        var picture = IdentifierStore.Build(document);

        Assert.Equal(7, picture.Entries.Count);
        Assert.Equal(144, picture.Cells.Length);
        Assert.Equal(0, picture.HiddenWifi);
        Assert.Equal(0, picture.HiddenPortals);
        Assert.Equal(0, picture.HiddenMesh);

        var mavic = Assert.Single(picture.Entries, entry => entry.Ssid == "DJI-Mavic3-ABCD");
        Assert.Equal("drone", mavic.Kind);
        Assert.Equal("air", mavic.Domain);
        Assert.False(mavic.Military);
        Assert.True(mavic.Pinned);
        Assert.Equal(0.90, mavic.WingspanMeters);
        Assert.Equal("large", mavic.SizeClass);
        Assert.Equal(4, mavic.Rotors);
        Assert.Equal(180, mavic.RangeMeters);
        Assert.Equal("mavic.jpg", mavic.Image);
        var lane = RadarGrid.Lane("DJI-Mavic3-ABCD  60:60:1F:10:20:30");
        var cell = RadarGrid.Place(180, lane);
        Assert.Equal(cell.Column, mavic.CellColumn);
        Assert.Equal(cell.Row, mavic.CellRow);

        Assert.Equal(["airspace", "groundspace", "seaspace"], picture.Spaces.Select(space => space.Name));
        var air = picture.Spaces[0];
        var ground = picture.Spaces[1];
        var seaSpace = picture.Spaces[2];
        Assert.All(picture.Spaces, space => Assert.Equal(144, space.Cells.Length));
        Assert.Equal(1, air.Cells[mavic.CellRow * 12 + mavic.CellColumn]);
        Assert.NotEqual(1, ground.Cells[mavic.CellRow * 12 + mavic.CellColumn]);
        Assert.NotEqual(1, seaSpace.Cells[mavic.CellRow * 12 + mavic.CellColumn]);

        var mesh = Assert.Single(picture.Entries, entry => entry.Kind == "drone-mesh");
        Assert.Equal("Meshtastic-ab12", mesh.Ssid);
        Assert.True(mesh.Pinned);
        Assert.Equal(0.45, mesh.WingspanMeters);
        Assert.Equal("medium", mesh.SizeClass);
        Assert.Equal(mavic.CellColumn, mesh.CellColumn);
        Assert.Equal(mavic.CellRow, mesh.CellRow);
        Assert.Equal("mesh.jpg", mesh.Image);

        var balloon = Assert.Single(picture.Entries, entry => entry.Kind == "weather-balloon");
        Assert.Equal(3, balloon.WingspanMeters);
        Assert.Equal("aircraft", balloon.SizeClass);
        Assert.False(balloon.Pinned);
        Assert.Equal(DroneRadar.RangeFromSignal(-80), balloon.RangeMeters);

        var plane = Assert.Single(picture.Entries, entry => entry.Kind == "airplane");
        Assert.Equal("Cessna-172", plane.Ssid);
        Assert.Equal(11, plane.WingspanMeters);
        Assert.False(plane.Military);
        Assert.Equal("cessna.jpg", plane.Image);

        var jet = Assert.Single(picture.Entries, entry => entry.Kind == "jet");
        Assert.Equal("F-16-Viper", jet.Ssid);
        Assert.True(jet.Military);
        Assert.Equal(28, jet.WingspanMeters);
        Assert.Equal("heavy", jet.SizeClass);
        Assert.Equal("f16.jpg", jet.Image);

        var land = Assert.Single(picture.Entries, entry => entry.Kind == "land");
        Assert.Equal("HMMWV-4", land.Ssid);
        Assert.True(land.Military);
        Assert.Equal(6, land.WingspanMeters);
        Assert.Equal("hmmwv.jpg", land.Image);

        var sea = Assert.Single(picture.Entries, entry => entry.Kind == "sea");
        Assert.Equal("Harbor boat", sea.Ssid);
        Assert.False(sea.Military);
        Assert.Equal(20, sea.WingspanMeters);
        Assert.Equal("heavy", sea.SizeClass);
        Assert.Equal("boat.jpg", sea.Image);
        Assert.Equal(0.62, picture.Spaces[1].Cells[land.CellRow * 12 + land.CellColumn]);
        Assert.Equal(0.62, picture.Spaces[2].Cells[sea.CellRow * 12 + sea.CellColumn]);
        Assert.Equal("air", picture.Spaces[0].Domain);
        Assert.Equal("land", picture.Spaces[1].Domain);
        Assert.Equal("sea", picture.Spaces[2].Domain);

        foreach (var entry in picture.Entries)
            Assert.True(File.Exists(Path.Combine(root, "identifiers", "images", entry.Image)));

        var exported = JsonSerializer.Deserialize<IdentifierPicture>(
            File.ReadAllBytes(Path.Combine(root, "identifiers", "picture.json")),
            IdentifierStore.Json);
        Assert.NotNull(exported);
        Assert.Equal(picture.Entries.Select(entry => entry.Name), exported!.Entries.Select(entry => entry.Name));
        Assert.Equal(picture.Cells, exported.Cells);
        Assert.Equal(picture.Spaces.Select(space => space.Name), exported.Spaces.Select(space => space.Name));
    }

    [Fact]
    public void AddedRadioIsSealedAndOpensWithTheSamePassphrase()
    {
        var root = RepoRoot();
        var dir = Directory.CreateTempSubdirectory("id-node");
        try
        {
            var vault = Path.Combine(dir.FullName, "identifiers.node");
            var images = Path.Combine(root, "identifiers", "images");
            var catalog = Path.Combine(root, "identifiers", "catalog.json");
            var store = IdentifierStore.Open(vault, catalog, "test-key-1");
            store.Add(new IdentifierRecord
            {
                Ssid = "Radiosonde-9",
                Bssid = "10:00:00:00:00:99",
                Strength = -78,
                Image = "balloon.jpg"
            }, images);

            var opened = IdentifierStore.Open(vault, catalog, "test-key-1");
            var added = Assert.Single(opened.Picture().Entries, entry => entry.Ssid == "Radiosonde-9");
            Assert.Equal("weather-balloon", added.Kind);
            Assert.Equal("balloon.jpg", added.Image);
            Assert.Throws<ArgumentException>(() => store.Add(new IdentifierRecord
            {
                Ssid = "Nope",
                Bssid = "10:00:00:00:00:98",
                Strength = -40,
                Image = "../catalog.json"
            }, images));
            Assert.Throws<CryptographicException>(() => IdentifierVault.Open(File.ReadAllBytes(vault), "wrong-key-1"));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void VaultOpensOnlyWithTheSamePassphrase()
    {
        var plain = "{\"echoDetected\":true,\"echoLevelDbfs\":-20,\"echoRangeMeters\":180,\"records\":[]}"u8.ToArray();
        var sealedBytes = IdentifierVault.Seal(plain, "test-key-1");
        var opened = IdentifierVault.Open(sealedBytes, "test-key-1");
        Assert.Equal(plain, opened);

        Assert.Throws<CryptographicException>(() => IdentifierVault.Open(sealedBytes, "other-key"));

        sealedBytes[60] ^= 0x5A;
        Assert.Throws<CryptographicException>(() => IdentifierVault.Open(sealedBytes, "test-key-1"));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Shadow.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not find the repository root.");
    }
}

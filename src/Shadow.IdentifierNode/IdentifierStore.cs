using System.Text.Json;
using System.Text.Json.Serialization;
using Shadow.Acoustic;

namespace Shadow.IdentifierNode;

public sealed class IdentifierDocument
{
    public bool EchoDetected { get; set; } = true;
    public double EchoLevelDbfs { get; set; }
    public double EchoRangeMeters { get; set; }
    public List<IdentifierRecord> Records { get; set; } = [];
}

public sealed class IdentifierRecord
{
    public string Ssid { get; set; } = "";
    public string Bssid { get; set; } = "";
    public int Strength { get; set; }
    public string Image { get; set; } = "";
}

public sealed class IdentifierEntry
{
    public required string Ssid { get; init; }
    public required string Bssid { get; init; }
    public required string Image { get; init; }
    public required string ImageUrl { get; init; }
    public required string Mark { get; init; }
    public required string Name { get; init; }
    public required string ApId { get; init; }
    public required string SizeClass { get; init; }
    public required double WingspanMeters { get; init; }
    public required int Rotors { get; init; }
    public double? RangeMeters { get; init; }
    public required string Why { get; init; }
    public required string Kind { get; init; }
    public required string Domain { get; init; }
    public required bool Military { get; init; }
    public required int Signal { get; init; }
    public required bool Pinned { get; init; }
    public required int CellColumn { get; init; }
    public required int CellRow { get; init; }
}

public sealed class IdentifierPicture
{
    public required bool EchoDetected { get; init; }
    public required double EchoLevelDbfs { get; init; }
    public required double EchoRangeMeters { get; init; }
    public required int HiddenWifi { get; init; }
    public required int HiddenPortals { get; init; }
    public required int HiddenMesh { get; init; }
    public required double[] Cells { get; init; }
    public required IReadOnlyList<RadarSpace> Spaces { get; init; }
    public required IReadOnlyList<IdentifierEntry> Entries { get; init; }
    public string Protection { get; init; } = "AES-256-GCM";
}

public sealed class IdentifierStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly string[] KindOrder =
    [
        "drone", "drone-mesh", "weather-balloon", "airplane", "jet", "land", "sea"
    ];

    private readonly string _vaultPath;
    private readonly string _passphrase;
    private readonly IdentifierDocument _document;
    private readonly object _gate = new();

    private IdentifierStore(string vaultPath, string passphrase, IdentifierDocument document)
    {
        _vaultPath = vaultPath;
        _passphrase = passphrase;
        _document = document;
    }

    public static IdentifierDocument ReadCatalog(string catalogPath)
    {
        var document = JsonSerializer.Deserialize<IdentifierDocument>(File.ReadAllBytes(catalogPath), Json)
            ?? throw new InvalidDataException("identifiers/catalog.json is empty.");
        document.Records ??= [];
        return document;
    }

    public static IdentifierStore Open(string vaultPath, string catalogPath, string passphrase)
    {
        IdentifierDocument document;
        if (File.Exists(vaultPath))
        {
            var plain = IdentifierVault.Open(File.ReadAllBytes(vaultPath), passphrase);
            document = JsonSerializer.Deserialize<IdentifierDocument>(plain, Json)
                ?? throw new InvalidDataException("The identifier node opened, but it held no database.");
            document.Records ??= [];
        }
        else
        {
            document = ReadCatalog(catalogPath);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(vaultPath))!);
            WriteVault(vaultPath, document, passphrase);
        }

        return new IdentifierStore(vaultPath, passphrase, document);
    }

    public IdentifierPicture Picture()
    {
        lock (_gate)
            return Build(_document);
    }

    public void Add(IdentifierRecord record, string imagesDirectory)
    {
        record.Ssid = record.Ssid.Trim();
        record.Bssid = record.Bssid.Trim();
        record.Image = record.Image.Trim();
        if (record.Ssid.Length is 0 or > 64)
            throw new ArgumentException("SSID must be 1 to 64 characters.");
        if (record.Bssid.Length is 0 or > 32)
            throw new ArgumentException("BSSID must be 1 to 32 characters.");
        if (record.Strength is < -120 or > 100)
            throw new ArgumentException("Strength must be a dBm value from -120 to 0, or a percent from 1 to 100.");
        if (record.Image.Length > 0 && !IsSafeImage(record.Image, imagesDirectory))
            throw new ArgumentException("Image must be a file name that already exists in identifiers/images.");

        lock (_gate)
        {
            _document.Records.Add(record);
            WriteVault(_vaultPath, _document, _passphrase);
        }
    }

    public static IdentifierPicture Build(IdentifierDocument document)
    {
        var points = document.Records
            .Select(record => new AccessPoint(record.Ssid, record.Bssid, record.Strength))
            .ToList();
        var radar = DroneRadar.Select(
            document.EchoDetected,
            document.EchoLevelDbfs,
            document.EchoRangeMeters,
            points);

        var entries = new List<IdentifierEntry>();
        foreach (var model in radar.Drones)
        {
            var record = document.Records.FirstOrDefault(item => Label(item) == model.ApId);
            var image = record?.Image ?? "";
            entries.Add(new IdentifierEntry
            {
                Ssid = SsidOf(model.ApId, record),
                Bssid = record?.Bssid ?? "",
                Image = image,
                ImageUrl = image.Length == 0 ? "" : "/images/" + image,
                Mark = AirframeSketch.Mark(model.Kind),
                Name = model.Name,
                ApId = model.ApId,
                SizeClass = model.SizeClass,
                WingspanMeters = model.WingspanMeters,
                Rotors = model.Rotors,
                RangeMeters = model.RangeMeters,
                Why = model.Why,
                Kind = model.Kind,
                Domain = model.Domain,
                Military = model.Military,
                Signal = model.Signal,
                Pinned = model.Pinned,
                CellColumn = model.CellColumn,
                CellRow = model.CellRow
            });
        }

        entries.Sort(static (left, right) =>
        {
            int order = Index(left.Kind).CompareTo(Index(right.Kind));
            return order != 0 ? order : string.Compare(left.Ssid, right.Ssid, StringComparison.OrdinalIgnoreCase);
        });

        return new IdentifierPicture
        {
            EchoDetected = document.EchoDetected,
            EchoLevelDbfs = document.EchoLevelDbfs,
            EchoRangeMeters = document.EchoRangeMeters,
            HiddenWifi = radar.HiddenWifi,
            HiddenPortals = radar.HiddenPortals,
            HiddenMesh = radar.HiddenMesh,
            Cells = radar.Cells,
            Spaces = radar.Spaces,
            Entries = entries
        };
    }

    private static int Index(string kind)
    {
        int index = Array.IndexOf(KindOrder, kind);
        return index < 0 ? KindOrder.Length : index;
    }

    private static string SsidOf(string apId, IdentifierRecord? record)
    {
        if (record is not null && record.Ssid.Length > 0)
            return record.Ssid;
        var split = apId.IndexOf("  ", StringComparison.Ordinal);
        return split < 0 ? apId : apId[..split];
    }

    private static string Label(IdentifierRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.Ssid))
            return record.Bssid;
        if (string.IsNullOrWhiteSpace(record.Bssid))
            return record.Ssid;
        return record.Ssid + "  " + record.Bssid;
    }

    private static bool IsSafeImage(string name, string imagesDirectory)
    {
        if (name.IndexOfAny(['/', '\\', ':']) >= 0 || name.Contains("..", StringComparison.Ordinal))
            return false;
        foreach (char ch in name)
        {
            if (ch is not ((>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '_' or '-'))
                return false;
        }

        var root = Path.GetFullPath(imagesDirectory);
        var file = Path.GetFullPath(Path.Combine(root, name));
        return file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && File.Exists(file);
    }

    private static void WriteVault(string vaultPath, IdentifierDocument document, string passphrase)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(document, Json);
        var sealedBytes = IdentifierVault.Seal(plain, passphrase);
        var temp = vaultPath + ".tmp";
        File.WriteAllBytes(temp, sealedBytes);
        File.Move(temp, vaultPath, overwrite: true);
    }
}

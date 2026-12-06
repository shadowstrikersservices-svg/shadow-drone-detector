namespace Shadow.Acoustic;

public readonly record struct AccessPoint(string Ssid, string Bssid, int Strength);

public sealed record DroneModel
{
    public required string Name { get; init; }
    public required string ApId { get; init; }
    public required string SizeClass { get; init; }
    public required double WingspanMeters { get; init; }
    public required int Rotors { get; init; }
    public double? RangeMeters { get; init; }
    public required string Why { get; init; }
    public string Kind { get; init; } = "drone";
    public string Domain { get; init; } = "air";
    public bool Military { get; init; }
    public int Signal { get; init; }
    public bool Pinned { get; init; }
    public int CellColumn { get; init; } = -1;
    public int CellRow { get; init; } = -1;
}

public sealed record RadarPicture
{
    public required IReadOnlyList<DroneModel> Drones { get; init; }
    public required int HiddenWifi { get; init; }
    public required int HiddenPortals { get; init; }
    public int HiddenMesh { get; init; }
    public double[] Cells { get; init; } = [];
    public bool EchoDetected { get; init; }
    public double? EchoRangeMeters { get; init; }
    public IReadOnlyList<RadarSpace> Spaces { get; init; } = [];
}

public sealed record RadarSpace
{
    public required string Name { get; init; }
    public required string Domain { get; init; }
    public required double[] Cells { get; init; }
}

/// <summary>
/// 12 by 12 board. The sensor sits in the middle. One cell is about 43 m, and the edge is the 1.5 s echo window.
/// A ping lights the whole range ring. A radio is pinned to one cell on that ring only when its signal distance agrees.
/// </summary>
public static class RadarGrid
{
    public const int Size = 12;

    public static double MaxRangeMeters =>
        AcousticSensor.ProbeRecordMilliseconds / 1000.0 * AcousticSensor.SpeedOfSound / 2.0;

    public static int Lane(string apId)
    {
        int hash = 17;
        foreach (char ch in apId.Trim().ToUpperInvariant())
            hash = unchecked(hash * 31 + ch);
        int lane = hash % Size;
        return lane < 0 ? lane + Size : lane;
    }

    public static (int Column, int Row) Place(double rangeMeters, int lane)
    {
        double cells = Math.Clamp(rangeMeters / MaxRangeMeters, 0, 1) * (Size / 2.0);
        if (cells < 0.45)
            cells = 0.45;
        double angle = (lane + 0.5) / Size * Math.PI * 2.0;
        double x = Size / 2.0 + Math.Sin(angle) * cells;
        double y = Size / 2.0 - Math.Cos(angle) * cells;
        int column = Math.Clamp((int)Math.Floor(x), 0, Size - 1);
        int row = Math.Clamp((int)Math.Floor(y), 0, Size - 1);
        return (column, row);
    }

    public static double[] Paint(IReadOnlyList<DroneModel> contacts, bool echoDetected, double? echoRange)
    {
        var cells = new double[Size * Size];
        if (echoDetected && echoRange is double range)
            PaintRing(cells, range, 0.4);

        foreach (var contact in contacts)
        {
            if (contact.CellColumn < 0 || contact.CellRow < 0)
                continue;
            int index = contact.CellRow * Size + contact.CellColumn;
            if (index < 0 || index >= cells.Length)
                continue;
            cells[index] = Math.Max(cells[index], contact.Pinned ? 1 : 0.62);
        }

        return cells;
    }

    public static double[] PaintSpace(IReadOnlyList<DroneModel> contacts, string domain, bool echoDetected, double? echoRange)
    {
        var cells = new double[Size * Size];
        if (echoDetected && echoRange is double range)
            PaintRing(cells, range, 0.4);

        foreach (var contact in contacts)
        {
            if (!string.Equals(contact.Domain, domain, StringComparison.OrdinalIgnoreCase))
                continue;
            if (contact.CellColumn < 0 || contact.CellRow < 0)
                continue;
            int index = contact.CellRow * Size + contact.CellColumn;
            if (index < 0 || index >= cells.Length)
                continue;
            cells[index] = Math.Max(cells[index], contact.Pinned ? 1 : 0.62);
        }

        return cells;
    }

    private static void PaintRing(double[] cells, double rangeMeters, double score)
    {
        double radius = Math.Clamp(rangeMeters / MaxRangeMeters, 0, 1) * (Size / 2.0);
        for (int row = 0; row < Size; row++)
        {
            for (int column = 0; column < Size; column++)
            {
                double dx = column + 0.5 - Size / 2.0;
                double dy = row + 0.5 - Size / 2.0;
                if (Math.Abs(Math.Sqrt(dx * dx + dy * dy) - radius) <= 0.55)
                    cells[row * Size + column] = Math.Max(cells[row * Size + column], score);
            }
        }
    }
}

/// <summary>
/// Keeps airborne and vehicle contacts. Ordinary Wi-Fi and evil-portal names stay hidden
/// unless a ping has already found an echo and that radio is the one being carried.
/// A mesh name is shown only when the ping says it is airborne, on a drone.
/// </summary>
public static class DroneRadar
{
    private readonly record struct Classified(AccessPoint Point, string Kind, string Domain, string Why);

    public static RadarPicture Select(
        bool echoDetected,
        double? echoLevelDbfs,
        double? rangeMeters,
        IReadOnlyList<AccessPoint> points)
    {
        var drones = new List<AccessPoint>();
        var balloons = new List<AccessPoint>();
        var jets = new List<AccessPoint>();
        var planes = new List<AccessPoint>();
        var seas = new List<AccessPoint>();
        var subs = new List<AccessPoint>();
        var lands = new List<AccessPoint>();
        var meshes = new List<AccessPoint>();
        var portals = new List<AccessPoint>();
        var wifis = new List<AccessPoint>();
        foreach (var point in points)
        {
            if (IsDroneRadio(point))
                drones.Add(point);
            else if (IsWeatherBalloon(point.Ssid))
                balloons.Add(point);
            else if (IsJet(point.Ssid))
                jets.Add(point);
            else if (IsAirplane(point.Ssid))
                planes.Add(point);
            else if (IsSubmarine(point.Ssid))
                subs.Add(point);
            else if (IsSeaVehicle(point.Ssid))
                seas.Add(point);
            else if (IsLandVehicle(point.Ssid))
                lands.Add(point);
            else if (IsMeshNode(point.Ssid))
                meshes.Add(point);
            else if (IsEvilPortal(point.Ssid))
                portals.Add(point);
            else
                wifis.Add(point);
        }

        var vehicles = new List<Classified>();
        AddAll(vehicles, drones, "drone", "air", "drone access point");
        AddAll(vehicles, balloons, "weather-balloon", "air", "weather balloon");
        AddAll(vehicles, jets, "jet", "air", "jet");
        AddAll(vehicles, planes, "airplane", "air", "airplane");
        AddAll(vehicles, seas, "sea", "sea", "water vehicle");
        AddAll(vehicles, subs, "submarine", "sea", "submarine");
        AddAll(vehicles, lands, "land", "land", "land vehicle");

        int hiddenMesh = meshes.Count;
        if (echoDetected)
        {
            AddAll(vehicles, meshes, "drone-mesh", "air", "mesh node on drone");
            hiddenMesh = 0;
        }

        int owner = OwnerIndex(vehicles, echoDetected, rangeMeters);
        bool droneOwns = owner >= 0 && vehicles[owner].Kind == "drone";
        var models = new List<DroneModel>();
        for (int i = 0; i < vehicles.Count; i++)
        {
            bool owns = i == owner;
            bool ridesDrone = vehicles[i].Kind == "drone-mesh" && droneOwns;
            models.Add(FromClassified(vehicles[i], echoDetected, echoLevelDbfs, rangeMeters, owns, ridesDrone, owner >= 0 ? vehicles[owner].Point : null));
        }

        int hiddenWifi = wifis.Count;
        int hiddenPortals = portals.Count;
        if (echoDetected && owner < 0)
        {
            bool anyAir = vehicles.Any(vehicle => vehicle.Domain == "air");
            if (!anyAir && portals.Count > 0)
            {
                var carried = portals.OrderByDescending(point => point.Strength).First();
                models.Add(FromClassified(new Classified(carried, "drone", "air", "portal carried by drone"), true, echoLevelDbfs, rangeMeters, true, false, null));
                hiddenPortals--;
            }
            else if (!anyAir && wifis.Count > 0)
            {
                var carried = wifis.OrderByDescending(point => point.Strength).First();
                models.Add(FromClassified(new Classified(carried, "drone", "air", "wifi carried by drone"), true, echoLevelDbfs, rangeMeters, true, false, null));
                hiddenWifi--;
            }
            else
            {
                models.Add(FromPing(echoLevelDbfs, rangeMeters));
            }
        }

        return new RadarPicture
        {
            Drones = models,
            HiddenWifi = hiddenWifi,
            HiddenPortals = hiddenPortals,
            HiddenMesh = hiddenMesh,
            Cells = RadarGrid.Paint(models, echoDetected, rangeMeters),
            EchoDetected = echoDetected,
            EchoRangeMeters = rangeMeters,
            Spaces =
            [
                new RadarSpace { Name = "airspace", Domain = "air", Cells = RadarGrid.PaintSpace(models, "air", echoDetected, rangeMeters) },
                new RadarSpace { Name = "groundspace", Domain = "land", Cells = RadarGrid.PaintSpace(models, "land", echoDetected, rangeMeters) },
                new RadarSpace { Name = "seaspace", Domain = "sea", Cells = RadarGrid.PaintSpace(models, "sea", echoDetected, rangeMeters) }
            ]
        };
    }

    public static bool IsDroneRadio(AccessPoint point)
    {
        if (IsDroneSsid(point.Ssid))
            return true;

        var oui = Oui(point.Bssid);
        return oui is "60:60:1F" or "34:D2:62" or "48:1C:B9" or "A0:14:3D";
    }

    public static bool IsEvilPortal(string? ssid)
    {
        var name = Normalize(ssid);
        if (name.Length == 0 || IsDroneSsid(name))
            return false;

        string[] bait =
        [
            "free wifi", "free wi-fi", "freewifi", "starbucks", "attwifi", "xfinity",
            "captive", "airport wifi", "hotel wifi", "free internet", "evil portal", "portal login"
        ];
        return bait.Any(name.Contains);
    }

    public static bool IsMeshNode(string? ssid)
    {
        var name = Normalize(ssid);
        if (name.Length == 0 || IsDroneSsid(name))
            return false;

        string[] marks = ["meshtastic", "meshcore", "mesh-core", "mesh core", "rnode", "mesh node", "lora mesh"];
        return marks.Any(name.Contains);
    }

    public static bool IsWeatherBalloon(string? ssid)
    {
        var name = Normalize(ssid);
        string[] marks = ["radiosonde", "weather balloon", "weatherballoon", "wx-balloon", "wxballoon", "hab-balloon", "meteo sonde", "balloon", "aerostat", "airship", "blimp"];
        return marks.Any(name.Contains);
    }

    public static bool IsJet(string? ssid)
    {
        var name = Normalize(ssid);
        if (name.Length == 0)
            return false;
        if (HasToken(name, "jet") || HasToken(name, "fighter"))
            return true;
        string[] marks = ["f-16", "f-22", "f-35", "f-18", "f16", "f22", "f35", "f18", "gulfstream", "737", "747", "777", "787", "a320", "a380"];
        return marks.Any(name.Contains);
    }

    public static bool IsAirplane(string? ssid)
    {
        var name = Normalize(ssid);
        if (name.Length == 0 || IsJet(name))
            return false;
        string[] marks =
        [
            "cessna", "piper", "airbus", "boeing", "airplane", "aircraft", "airliner",
            "c-130", "c130", "apache", "blackhawk", "black hawk", "osprey", "helicopter", "kc-135"
        ];
        return marks.Any(name.Contains);
    }

    public static bool IsSeaVehicle(string? ssid)
    {
        var name = Normalize(ssid);
        if (name.Length == 0)
            return false;
        if (HasToken(name, "boat") || HasToken(name, "ship") || HasToken(name, "yacht") || HasToken(name, "vessel") || HasToken(name, "carrier"))
            return true;
        string[] marks = ["destroyer", "dinghy", "usv", "seasat", "patrol boat", "watercraft"];
        return marks.Any(name.Contains);
    }

    public static bool IsSubmarine(string? ssid)
    {
        var name = Normalize(ssid);
        if (name.Length == 0)
            return false;
        if (HasToken(name, "sub") || HasToken(name, "submarine"))
            return true;
        string[] marks = ["submarine", "u-boat", "uboat", "ssn-", "ssbn"];
        return marks.Any(name.Contains);
    }

    public static string PictureWord(string? kind) => kind switch
    {
        "drone-mesh" => "drone",
        "weather-balloon" => "sky object",
        "airplane" or "jet" => "aircraft",
        "land" => "vehicle",
        "sea" => "water vehicle",
        "submarine" => "sub",
        _ => "drone"
    };

    public static string PhotoFile(string? kind) => kind switch
    {
        "drone-mesh" => "mesh.jpg",
        "weather-balloon" => "balloon.jpg",
        "airplane" => "cessna.jpg",
        "jet" => "f16.jpg",
        "land" => "hmmwv.jpg",
        "sea" => "boat.jpg",
        "submarine" => "sub.jpg",
        _ => "mavic.jpg"
    };

    public static bool IsLandVehicle(string? ssid)
    {
        var name = Normalize(ssid);
        if (name.Length == 0)
            return false;
        if (HasToken(name, "car") || HasToken(name, "truck") || HasToken(name, "tank") || HasToken(name, "jeep"))
            return true;
        string[] marks = ["humvee", "hmmwv", "jltv", "stryker", "bradley", "abrams", "mrap", "lav-25", "tesla", "ford", "chevy", "toyota", "gmc", "honda"];
        return marks.Any(name.Contains);
    }

    public static bool IsMilitary(string? ssid)
    {
        var name = Normalize(ssid);
        if (name.Length == 0)
            return false;
        string[] marks =
        [
            "military", "us army", "usmc", "usaf", "humvee", "hmmwv", "jltv", "stryker", "bradley",
            "abrams", "mrap", "lav-25", "f-16", "f-22", "f-35", "f-18", "f16", "f22", "f35", "f18",
            "apache", "blackhawk", "black hawk", "osprey", "c-130", "c130", "reaper", "mq-9", "mq9",
            "submarine", "destroyer", "fighter"
        ];
        return marks.Any(name.Contains);
    }

    public static double? RangeFromSignal(int strength)
    {
        double dbm;
        if (strength < 0)
            dbm = strength;
        else if (strength is > 0 and <= 100)
            dbm = strength / 2.0 - 100.0;
        else
            return null;

        double range = Math.Pow(10, (-45.0 - dbm) / 22.0);
        if (double.IsNaN(range) || range <= 0)
            return null;
        return Math.Clamp(range, 1, RadarGrid.MaxRangeMeters);
    }

    public static double WingspanMeters(double echoLevelDbfs, double rangeMeters)
    {
        double compensated = echoLevelDbfs + 20.0 * Math.Log10(Math.Max(rangeMeters, 1));
        if (compensated < -45)
            return 0.16;
        if (compensated < -30)
            return 0.28;
        if (compensated < -15)
            return 0.50;
        if (compensated < 40)
            return 0.90;
        if (compensated < 55)
            return 12;
        return 30;
    }

    private static void AddAll(List<Classified> vehicles, List<AccessPoint> points, string kind, string domain, string why)
    {
        foreach (var point in points.OrderByDescending(point => point.Strength))
            vehicles.Add(new Classified(point, kind, domain, why));
    }

    private static int OwnerIndex(List<Classified> vehicles, bool echoDetected, double? rangeMeters)
    {
        if (!echoDetected || rangeMeters is not double echoRange)
            return -1;

        int owner = -1;
        double best = double.MaxValue;
        for (int i = 0; i < vehicles.Count; i++)
        {
            if (RangeFromSignal(vehicles[i].Point.Strength) is not double signalRange)
                continue;
            double delta = Math.Abs(Math.Log(signalRange) - Math.Log(Math.Max(echoRange, 1)));
            if (delta < best)
            {
                best = delta;
                owner = i;
            }
        }

        if (owner < 0)
            return -1;

        double agreed = RangeFromSignal(vehicles[owner].Point.Strength)!.Value;
        double ratio = Math.Max(agreed, echoRange) / Math.Max(1, Math.Min(agreed, echoRange));
        return ratio <= 2 ? owner : -1;
    }

    private static DroneModel FromClassified(
        Classified vehicle,
        bool echoDetected,
        double? echoLevelDbfs,
        double? echoRange,
        bool ownsEcho,
        bool ridesDrone,
        AccessPoint? ridePoint)
    {
        double? plotted = ownsEcho || ridesDrone
            ? echoRange
            : RangeFromSignal(vehicle.Point.Strength);
        bool acoustic = ownsEcho && vehicle.Kind is "drone" or "drone-mesh" && echoLevelDbfs is double;
        double span = acoustic
            ? WingspanMeters(echoLevelDbfs!.Value, echoRange ?? plotted ?? 10)
            : FamilySpan(vehicle.Point.Ssid, vehicle.Kind);
        var lanePoint = ridesDrone && ridePoint is AccessPoint ride ? ride : vehicle.Point;
        int column = -1;
        int row = -1;
        if (plotted is double range)
            (column, row) = RadarGrid.Place(range, RadarGrid.Lane(ApLabel(lanePoint)));

        return new DroneModel
        {
            Name = FamilyName(vehicle.Point.Ssid, span, vehicle.Kind),
            ApId = ApLabel(vehicle.Point),
            SizeClass = SizeClass(span),
            WingspanMeters = span,
            Rotors = vehicle.Kind is "drone" or "drone-mesh" ? RotorsFor(vehicle.Point.Ssid) : 0,
            RangeMeters = plotted,
            Why = vehicle.Why,
            Kind = vehicle.Kind,
            Domain = vehicle.Domain,
            Military = IsMilitary(vehicle.Point.Ssid),
            Signal = vehicle.Point.Strength,
            Pinned = ownsEcho || ridesDrone,
            CellColumn = column,
            CellRow = row
        };
    }

    private static DroneModel FromPing(double? echoLevelDbfs, double? rangeMeters)
    {
        double span = echoLevelDbfs is double level
            ? WingspanMeters(level, rangeMeters ?? 10)
            : 0.40;
        string kind = span >= 20 ? "jet" : span >= 5 ? "airplane" : "drone";
        int column = -1;
        int row = -1;
        if (rangeMeters is double range)
            (column, row) = RadarGrid.Place(range, RadarGrid.Lane("ping only"));

        return new DroneModel
        {
            Name = $"Ping-sized {SizeClass(span)}",
            ApId = "ping only",
            SizeClass = SizeClass(span),
            WingspanMeters = span,
            Rotors = kind == "drone" ? 4 : 0,
            RangeMeters = rangeMeters,
            Why = "size from ping",
            Kind = kind,
            Domain = "air",
            Pinned = false,
            CellColumn = column,
            CellRow = row
        };
    }

    private static bool IsDroneSsid(string? ssid)
    {
        var name = Normalize(ssid);
        if (name.Length == 0)
            return false;

        string[] marks =
        [
            "dji", "mavic", "avata", "phantom", "inspire", "matrice", "tello", "ryze",
            "parrot", "anafi", "bebop", "autel", "skydio", "holystone", "holy stone",
            "potensic", "hubsan", "fimi", "drone-", "mq-9", "mq9", "reaper"
        ];
        return marks.Any(name.Contains);
    }

    private static string FamilyName(string ssid, double span, string kind)
    {
        var name = ssid.Trim();
        if (name.Length == 0)
            name = kind == "drone" ? "Unnamed drone radio" : "Unnamed " + kind;
        return $"{name}  {span:0.00} m";
    }

    private static double FamilySpan(string ssid, string kind)
    {
        if (kind == "drone")
        {
            var name = ssid.ToLowerInvariant();
            if (name.Contains("matrice") || name.Contains("inspire"))
                return 0.90;
            if (name.Contains("mini") || name.Contains("tello") || name.Contains("spark"))
                return 0.20;
            if (name.Contains("mavic") || name.Contains("avata") || name.Contains("air") || name.Contains("autel") || name.Contains("skydio") || name.Contains("anafi"))
                return 0.45;
            return 0.40;
        }

        return kind switch
        {
            "drone-mesh" => 0.45,
            "weather-balloon" => 3,
            "airplane" => 11,
            "jet" => 28,
            "land" => 6,
            "sea" => 20,
            "submarine" => 110,
            _ => 0.40
        };
    }

    private static int RotorsFor(string ssid)
    {
        var name = ssid.ToLowerInvariant();
        return name.Contains("matrice") || name.Contains("hex") ? 6 : 4;
    }

    private static string SizeClass(double span)
    {
        if (span < 0.22)
            return "mini";
        if (span < 0.38)
            return "small";
        if (span < 0.70)
            return "medium";
        if (span < 2)
            return "large";
        if (span < 20)
            return "aircraft";
        return "heavy";
    }

    private static string ApLabel(AccessPoint point)
    {
        if (string.IsNullOrWhiteSpace(point.Ssid))
            return point.Bssid;
        if (string.IsNullOrWhiteSpace(point.Bssid))
            return point.Ssid;
        return point.Ssid + "  " + point.Bssid;
    }

    private static string Normalize(string? ssid) => (ssid ?? "").Trim().ToLowerInvariant();

    private static bool HasToken(string name, string token)
    {
        int index = 0;
        while ((index = name.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
        {
            bool start = index == 0 || !char.IsLetterOrDigit(name[index - 1]);
            int end = index + token.Length;
            bool stop = end >= name.Length || !char.IsLetterOrDigit(name[end]);
            if (start && stop)
                return true;
            index += token.Length;
        }

        return false;
    }

    private static string? Oui(string? bssid)
    {
        if (string.IsNullOrWhiteSpace(bssid))
            return null;
        var parts = bssid.Split(':');
        if (parts.Length < 3)
            return null;
        return string.Join(':', parts[0], parts[1], parts[2]).ToUpperInvariant();
    }
}

public static class AirframeSketch
{
    public const int RevolutionMilliseconds = 18_000;

    public readonly record struct Segment(float X1, float Y1, float X2, float Y2);

    public static (float X, float Y) Turn(float x, float y, double fraction)
    {
        double radians = fraction * Math.PI * 2.0;
        float cos = (float)Math.Cos(radians);
        float sin = (float)Math.Sin(radians);
        return (x * cos - y * sin, x * sin + y * cos);
    }

    public static string Mark(string? kind) => kind switch
    {
        "drone-mesh" => "M",
        "weather-balloon" => "B",
        "airplane" => "A",
        "jet" => "J",
        "land" => "L",
        "sea" => "S",
        "submarine" => "U",
        _ => "D"
    };

    public static IReadOnlyList<Segment> For(string? kind, int rotors) => kind switch
    {
        "weather-balloon" => Balloon(),
        "airplane" => FixedWing(swept: false),
        "jet" => FixedWing(swept: true),
        "land" => Land(),
        "sea" => Sea(),
        "submarine" => Submarine(),
        "drone-mesh" => Mesh(rotors),
        _ => TopView(rotors)
    };

    public static IReadOnlyList<Segment> TopView(int rotors)
    {
        int count = rotors >= 6 ? 6 : 4;
        var lines = new List<Segment>();
        AddRect(lines, -0.16f, -0.12f, 0.16f, 0.12f);
        for (int i = 0; i < count; i++)
        {
            double angle = Math.PI * 2 * i / count + Math.PI / count;
            float x = (float)Math.Cos(angle);
            float y = (float)Math.Sin(angle);
            lines.Add(new Segment(0, 0, x, y));
            AddCircle(lines, x, y, 0.16f, 10);
        }

        return lines;
    }

    private static IReadOnlyList<Segment> Mesh(int rotors)
    {
        var lines = new List<Segment>(TopView(rotors));
        lines.Add(new Segment(0, 0.12f, 0, 0.42f));
        lines.Add(new Segment(-0.12f, 0.42f, 0.12f, 0.42f));
        return lines;
    }

    private static IReadOnlyList<Segment> Balloon()
    {
        var lines = new List<Segment>();
        AddCircle(lines, 0, -0.25f, 0.62f, 16);
        lines.Add(new Segment(0, 0.37f, 0, 0.72f));
        AddRect(lines, -0.12f, 0.72f, 0.12f, 0.92f);
        return lines;
    }

    private static IReadOnlyList<Segment> FixedWing(bool swept)
    {
        var lines = new List<Segment>
        {
            new(0, -0.9f, 0, 0.75f),
            new(-0.28f, 0.62f, 0.28f, 0.62f),
            new(0, 0.45f, 0, 0.75f)
        };
        if (swept)
        {
            lines.Add(new Segment(-0.95f, 0.28f, 0, -0.15f));
            lines.Add(new Segment(0.95f, 0.28f, 0, -0.15f));
        }
        else
        {
            lines.Add(new Segment(-1f, 0.05f, 1f, 0.05f));
        }

        return lines;
    }

    private static IReadOnlyList<Segment> Land()
    {
        var lines = new List<Segment>();
        AddRect(lines, -0.72f, -0.28f, 0.72f, 0.28f);
        AddRect(lines, -0.62f, -0.42f, -0.38f, -0.28f);
        AddRect(lines, 0.38f, -0.42f, 0.62f, -0.28f);
        AddRect(lines, -0.62f, 0.28f, -0.38f, 0.42f);
        AddRect(lines, 0.38f, 0.28f, 0.62f, 0.42f);
        return lines;
    }

    private static IReadOnlyList<Segment> Sea()
    {
        return
        [
            new Segment(0, -0.9f, 0.38f, 0.7f),
            new Segment(0.38f, 0.7f, -0.38f, 0.7f),
            new Segment(-0.38f, 0.7f, 0, -0.9f),
            new Segment(-0.16f, 0.15f, 0.16f, 0.15f)
        ];
    }

    private static IReadOnlyList<Segment> Submarine()
    {
        return
        [
            new Segment(-0.95f, 0.08f, 0.82f, 0.08f),
            new Segment(-0.95f, 0.08f, -0.62f, -0.12f),
            new Segment(-0.62f, -0.12f, 0.62f, -0.12f),
            new Segment(0.62f, -0.12f, 0.9f, 0.08f),
            new Segment(-0.08f, -0.12f, -0.08f, -0.46f),
            new Segment(-0.08f, -0.46f, 0.24f, -0.46f),
            new Segment(0.24f, -0.46f, 0.24f, -0.12f),
            new Segment(0.7f, -0.12f, 0.98f, -0.32f)
        ];
    }

    private static void AddRect(List<Segment> lines, float left, float top, float right, float bottom)
    {
        lines.Add(new Segment(left, top, right, top));
        lines.Add(new Segment(right, top, right, bottom));
        lines.Add(new Segment(right, bottom, left, bottom));
        lines.Add(new Segment(left, bottom, left, top));
    }

    private static void AddCircle(List<Segment> lines, float cx, float cy, float radius, int steps)
    {
        float previousX = cx + radius;
        float previousY = cy;
        for (int i = 1; i <= steps; i++)
        {
            double angle = Math.PI * 2 * i / steps;
            float x = cx + radius * (float)Math.Cos(angle);
            float y = cy + radius * (float)Math.Sin(angle);
            lines.Add(new Segment(previousX, previousY, x, y));
            previousX = x;
            previousY = y;
        }
    }
}

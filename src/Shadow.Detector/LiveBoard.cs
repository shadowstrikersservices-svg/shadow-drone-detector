using Shadow.Acoustic;

namespace Shadow.Detector;

/// <summary>Latest probe reading for the on-screen feed.</summary>
static class LiveBoard
{
    static readonly object Gate = new();
    static RadarPicture _picture = new()
    {
        Drones = [],
        HiddenWifi = 0,
        HiddenPortals = 0
    };

    public static void Post(RadarPicture picture, string sonar)
    {
        lock (Gate)
        {
            _picture = picture;
            Sonar = sonar;
        }
    }

    public static void Fail(string message)
    {
        lock (Gate)
            Error = message;
    }

    public static RadarPicture Picture
    {
        get
        {
            lock (Gate)
                return _picture;
        }
    }

    public static string Sonar { get; private set; } = "SONAR quiet";

    public static string Error { get; private set; } = "";
}

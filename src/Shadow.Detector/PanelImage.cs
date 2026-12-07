#if !WINDOWS
using Shadow.Acoustic;

namespace Shadow.Detector;

/// <summary>
/// 640x480 picture for the Anbernic RG35XX+ panel. Same pixels go to SDL or the framebuffer.
/// </summary>
static class PanelImage
{
    public const int Width = 640;
    public const int Height = 480;

    public static byte[] Render()
    {
        var pixels = new byte[Width * Height * 4];
        var picture = LiveBoard.Picture;
        DrawBox(pixels, picture);
        DrawSide(pixels, picture);
        return pixels;
    }

    static void DrawBox(byte[] pixels, RadarPicture picture)
    {
        const int width = 400;
        float scale = 150f;
        float ox = 200f;
        float oy = 280f;
        double turn = (Environment.TickCount64 % 16000) / 16000.0 * Math.PI * 2;
        float cos = (float)Math.Cos(turn);
        float sin = (float)Math.Sin(turn);

        (int X, int Y) Project(float x, float y, float z)
        {
            float dx = x - 0.5f;
            float dy = y - 0.5f;
            float xr = 0.5f + dx * cos - dy * sin;
            float yr = 0.5f + dx * sin + dy * cos;
            return ((int)(ox + (xr - yr) * 0.8660254f * scale), (int)(oy + (xr + yr) * 0.5f * scale - z * scale));
        }

        void Edge(float x1, float y1, float z1, float x2, float y2, float z2, byte r, byte g, byte b)
        {
            var a = Project(x1, y1, z1);
            var c = Project(x2, y2, z2);
            Line(pixels, a.X, a.Y, c.X, c.Y, r, g, b);
        }

        for (var n = 0; n <= 11; n++)
        {
            float t = n / 11f;
            Edge(t, 0, 0, t, 1, 0, 70, 70, 70);
            Edge(0, t, 0, 1, t, 0, 70, 70, 70);
        }

        Edge(0, 0, 0, 1, 0, 0, 184, 184, 184);
        Edge(1, 0, 0, 1, 1, 0, 184, 184, 184);
        Edge(1, 1, 0, 0, 1, 0, 184, 184, 184);
        Edge(0, 1, 0, 0, 0, 0, 184, 184, 184);
        Edge(0, 0, 1, 1, 0, 1, 184, 184, 184);
        Edge(1, 0, 1, 1, 1, 1, 184, 184, 184);
        Edge(1, 1, 1, 0, 1, 1, 184, 184, 184);
        Edge(0, 1, 1, 0, 0, 1, 184, 184, 184);
        Edge(0, 0, 0, 0, 0, 1, 184, 184, 184);
        Edge(1, 0, 0, 1, 0, 1, 184, 184, 184);
        Edge(1, 1, 0, 1, 1, 1, 184, 184, 184);
        Edge(0, 1, 0, 0, 1, 1, 184, 184, 184);

        if (picture.EchoDetected && picture.EchoRangeMeters is double range)
        {
            float radius = Math.Min(0.47f, (float)(range / 257.25) * 0.5f);
            (int X, int Y)? previous = null;
            for (var step = 0; step <= 48; step++)
            {
                double angle = step / 48.0 * Math.PI * 2;
                var point = Project(0.5f + radius * (float)Math.Sin(angle), 0.5f - radius * (float)Math.Cos(angle), 0.02f);
                if (previous is { } from)
                    Line(pixels, from.X, from.Y, point.X, point.Y, 225, 6, 0);
                previous = point;
            }
        }

        _ = width;
        Label(pixels, 8, 8, "RG35XX+", 225, 6, 0);
        Label(pixels, 8, 24, "5D BOX", 242, 242, 242);
        Label(pixels, 8, 40, LiveBoard.Sonar, 225, 6, 0);
    }

    static void DrawSide(byte[] pixels, RadarPicture picture)
    {
        Line(pixels, 400, 0, 400, Height - 1, 80, 80, 80);
        Label(pixels, 412, 8, "CAMERA", 225, 6, 0);
        Label(pixels, 412, 28, File.Exists("/dev/video0") ? "CAMERA READY" : "NO CAMERA", 184, 184, 184);
        Label(pixels, 412, 56, "RADIO", 225, 6, 0);
        var y = 76;
        if (picture.Drones.Count == 0)
        {
            Label(pixels, 412, y, "NO RADIO HIT", 242, 242, 242);
            return;
        }

        foreach (var drone in picture.Drones.Take(10))
        {
            var word = drone.Why.Contains("wifi", StringComparison.OrdinalIgnoreCase) ? "POSSIBLE DRONE" : DroneRadar.PictureWord(drone.Kind).ToUpperInvariant();
            var range = drone.RangeMeters is double meters ? $"{meters:0}M" : "";
            Label(pixels, 412, y, Trim($"{word} {range}", 18), 242, 242, 242);
            y += 16;
        }
    }

    static string Trim(string text, int length) => text.Length <= length ? text : text[..length];

    static void Line(byte[] pixels, int x0, int y0, int x1, int y1, byte r, byte g, byte b)
    {
        var dx = Math.Abs(x1 - x0);
        var dy = Math.Abs(y1 - y0);
        var sx = x0 < x1 ? 1 : -1;
        var sy = y0 < y1 ? 1 : -1;
        var err = dx - dy;
        while (true)
        {
            Plot(pixels, x0, y0, r, g, b);
            if (x0 == x1 && y0 == y1)
                break;
            var e2 = 2 * err;
            if (e2 > -dy)
            {
                err -= dy;
                x0 += sx;
            }

            if (e2 < dx)
            {
                err += dx;
                y0 += sy;
            }
        }
    }

    static void Plot(byte[] pixels, int x, int y, byte r, byte g, byte b)
    {
        if ((uint)x >= Width || (uint)y >= Height)
            return;
        var i = (y * Width + x) * 4;
        pixels[i] = b;
        pixels[i + 1] = g;
        pixels[i + 2] = r;
        pixels[i + 3] = 255;
    }

    static void Label(byte[] pixels, int x, int y, string text, byte r, byte g, byte b)
    {
        var cursor = x;
        foreach (var ch in text.ToUpperInvariant())
        {
            if (!SdlFace.Glyphs.TryGetValue(ch, out var rows))
            {
                cursor += 6;
                continue;
            }

            for (var row = 0; row < 7; row++)
            {
                var bits = rows[row];
                for (var col = 0; col < 5; col++)
                {
                    if ((bits & (1 << (4 - col))) != 0)
                        Plot(pixels, cursor + col, y + row, r, g, b);
                }
            }

            cursor += 6;
        }
    }
}
#endif

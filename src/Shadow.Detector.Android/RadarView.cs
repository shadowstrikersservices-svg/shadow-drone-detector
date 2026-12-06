using Android.Graphics;
using Android.Views;
using Shadow.Acoustic;

namespace Shadow.Detector.Android;

public sealed class RadarView : View
{
    private static readonly long SweepMs = 4_000;

    private readonly Paint _ring = new() { Color = Color.ParseColor("#B8B8B8"), StrokeWidth = 2, AntiAlias = true };
    private readonly Paint _sweep = new() { Color = Color.ParseColor("#F2F2F2"), StrokeWidth = 3, AntiAlias = true };
    private readonly Paint _blip = new() { Color = Color.ParseColor("#E10600"), AntiAlias = true };
    private readonly Paint _sketch = new() { Color = Color.ParseColor("#FFFFFF"), StrokeWidth = 3, AntiAlias = true, StrokeCap = Paint.Cap.Round };
    private readonly Paint _text = new() { Color = Color.ParseColor("#FFFFFF"), TextSize = 32, AntiAlias = true };
    private readonly Paint _dim = new() { Color = Color.ParseColor("#8A8A8A"), TextSize = 28, AntiAlias = true };
    private readonly Paint _label = new() { Color = Color.ParseColor("#E10600"), TextSize = 28, AntiAlias = true };

    private IReadOnlyList<DroneModel> _drones = [];
    private double _echoRange;
    private int _hiddenWifi;
    private int _hiddenPortals;
    private int _hiddenMesh;
    private bool _ticking;

    public RadarView(global::Android.Content.Context context) : base(context)
    {
        _ring.SetStyle(Paint.Style.Stroke);
        _sweep.SetStyle(Paint.Style.Stroke);
        _sketch.SetStyle(Paint.Style.Stroke);
        SetBackgroundColor(Color.ParseColor("#000000"));
    }

    public void SetPicture(RadarPicture picture)
    {
        _drones = picture.Drones;
        _echoRange = picture.EchoRangeMeters.GetValueOrDefault();
        _hiddenWifi = picture.HiddenWifi;
        _hiddenPortals = picture.HiddenPortals;
        _hiddenMesh = picture.HiddenMesh;
        Invalidate();
    }

    protected override void OnAttachedToWindow()
    {
        base.OnAttachedToWindow();
        _ticking = true;
        Post(Tick);
    }

    protected override void OnDetachedFromWindow()
    {
        _ticking = false;
        base.OnDetachedFromWindow();
    }

    private void Tick()
    {
        if (!_ticking)
            return;

        Invalidate();
        PostDelayed(Tick, 33);
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        int width = MeasureSpec.GetSize(widthMeasureSpec);
        int height = (int)(width * 1.05f + 320);
        SetMeasuredDimension(width, Math.Max(height, 760));
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float bottom = DrawMatrix(canvas, Width);
        DrawSchematic(canvas, Width, bottom, Height - 16);
    }

    private float DrawMatrix(Canvas canvas, float width)
    {
        float left = 12;
        float top = 8;
        float boxHeight = width * 0.92f;
        _ring.Color = Color.ParseColor("#B8B8B8");
        _ring.Alpha = 255;
        canvas.DrawRect(left, top, width - 12, top + boxHeight, _ring);
        canvas.DrawText("5D BOX", left + 16, top + 32, _label);

        float scale = width * 0.24f;
        float ox = width * 0.40f;
        float oy = top + boxHeight * 0.62f;
        const int turnMs = 16_000;
        double turn = (DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond % turnMs) / (double)turnMs * Math.PI * 2;
        float cos = (float)Math.Cos(turn);
        float sin = (float)Math.Sin(turn);
        PointF Project(float x, float y, float z)
        {
            float dx = x - 0.5f;
            float dy = y - 0.5f;
            float xr = 0.5f + dx * cos - dy * sin;
            float yr = 0.5f + dx * sin + dy * cos;
            return new(
                ox + (xr - yr) * 0.8660254f * scale,
                oy + (xr + yr) * 0.5f * scale - z * scale);
        }

        var outer = new PointF[8];
        var inner = new PointF[8];
        for (int i = 0; i < 8; i++)
        {
            float x = (i & 1) != 0 ? 1f : 0f;
            float y = (i & 2) != 0 ? 1f : 0f;
            float z = (i & 4) != 0 ? 1f : 0f;
            outer[i] = Project(x, y, z);
            inner[i] = Project(0.28f + x * 0.44f, 0.28f + y * 0.44f, 0.28f + z * 0.44f);
        }

        _ring.Alpha = 230;
        _sweep.Alpha = 140;
        for (int i = 0; i < 8; i++)
        {
            for (int bit = 1; bit <= 4; bit *= 2)
            {
                int j = i | bit;
                if (j == i)
                    continue;
                canvas.DrawLine(outer[i].X, outer[i].Y, outer[j].X, outer[j].Y, _ring);
                canvas.DrawLine(inner[i].X, inner[i].Y, inner[j].X, inner[j].Y, _sweep);
            }

            _ring.Alpha = 90;
            canvas.DrawLine(outer[i].X, outer[i].Y, inner[i].X, inner[i].Y, _ring);
            _ring.Alpha = 230;
        }

        _ring.Alpha = 80;
        _dim.TextSize = 18;
        for (int n = 0; n <= 11; n++)
        {
            float t = n / 11f;
            var a = Project(t, 0, 0);
            var b = Project(t, 1, 0);
            var c = Project(0, t, 0);
            var d = Project(1, t, 0);
            canvas.DrawLine(a.X, a.Y, b.X, b.Y, _ring);
            canvas.DrawLine(c.X, c.Y, d.X, d.Y, _ring);
            if (n % 2 != 0 && n != 11)
                continue;
            string dec = (n / 10.0).ToString("0.0");
            var xl = Project(t, -0.08f, 0);
            var yl = Project(-0.08f, t, 0);
            canvas.DrawText(dec, xl.X - 12, xl.Y, _dim);
            canvas.DrawText(dec, yl.X - 16, yl.Y, _dim);
        }

        for (int n = 0; n <= 11; n += 2)
        {
            float t = n / 11f;
            canvas.DrawLine(Project(t, 0, 0).X, Project(t, 0, 0).Y, Project(t, 0, 1).X, Project(t, 0, 1).Y, _ring);
            canvas.DrawLine(Project(0, t, 0).X, Project(0, t, 0).Y, Project(0, t, 1).X, Project(0, t, 1).Y, _ring);
            canvas.DrawLine(Project(t, 0, 1).X, Project(t, 0, 1).Y, Project(t, 1, 1).X, Project(t, 1, 1).Y, _ring);
            canvas.DrawLine(Project(0, t, 1).X, Project(0, t, 1).Y, Project(1, t, 1).X, Project(1, t, 1).Y, _ring);
        }

        _blip.SetStyle(Paint.Style.Stroke);
        _blip.StrokeWidth = 2;
        _label.TextSize = 22;
        foreach (var (name, z) in new[] { ("SEA", 0.16f), ("GROUND", 0.5f), ("AIR", 0.84f) })
        {
            canvas.DrawLine(Project(0, 0, z).X, Project(0, 0, z).Y, Project(1, 0, z).X, Project(1, 0, z).Y, _blip);
            canvas.DrawLine(Project(1, 0, z).X, Project(1, 0, z).Y, Project(1, 1, z).X, Project(1, 1, z).Y, _blip);
            canvas.DrawLine(Project(1, 1, z).X, Project(1, 1, z).Y, Project(0, 1, z).X, Project(0, 1, z).Y, _blip);
            canvas.DrawLine(Project(0, 1, z).X, Project(0, 1, z).Y, Project(0, 0, z).X, Project(0, 0, z).Y, _blip);
            var label = Project(0, 1, z);
            canvas.DrawText(name, Math.Max(8, label.X - 96), label.Y, _label);
        }

        _label.TextSize = 28;
        _blip.SetStyle(Paint.Style.Fill);
        _text.TextSize = 24;
        canvas.DrawText("X", Project(0.5f, -0.16f, 0).X, Project(0.5f, -0.16f, 0).Y, _text);
        canvas.DrawText("Y", Project(-0.16f, 0.5f, 0).X, Project(-0.16f, 0.5f, 0).Y, _text);
        canvas.DrawText("Z", Project(0, 0, 1.08f).X, Project(0, 0, 1.08f).Y, _text);
        canvas.DrawText("W", Project(0.22f, 0.22f, 0.9f).X, Project(0.22f, 0.22f, 0.9f).Y, _text);

        float radius = Math.Min(0.47f, (float)(_echoRange / 257.25) * 0.5f);
        PointF? previous = null;
        _blip.SetStyle(Paint.Style.Stroke);
        for (int step = 0; step <= 48; step++)
        {
            double angle = step / 48.0 * Math.PI * 2;
            var point = Project(0.5f + radius * (float)Math.Sin(angle), 0.5f - radius * (float)Math.Cos(angle), 0.02f);
            if (previous is PointF from)
                canvas.DrawLine(from.X, from.Y, point.X, point.Y, _blip);
            previous = point;
        }

        _blip.SetStyle(Paint.Style.Fill);
        double sweep = (DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond % SweepMs) / (double)SweepMs * Math.PI * 2;
        var floor = Project(0.5f, 0.5f, 0);
        var tip = Project(0.5f + 0.5f * (float)Math.Sin(sweep), 0.5f - 0.5f * (float)Math.Cos(sweep), 0);
        var raised = Project(0.5f + 0.5f * (float)Math.Sin(sweep), 0.5f - 0.5f * (float)Math.Cos(sweep), 1);
        _sweep.Alpha = 255;
        canvas.DrawLine(floor.X, floor.Y, tip.X, tip.Y, _sweep);
        canvas.DrawLine(tip.X, tip.Y, raised.X, raised.Y, _sweep);
        var crown = Project(0.5f, 0.5f, 1);
        canvas.DrawLine(raised.X, raised.Y, crown.X, crown.Y, _sweep);
        canvas.DrawText("V", raised.X + 8, raised.Y, _text);

        _text.TextSize = 20;
        float railX = Math.Min(width - 150, ox + scale * 1.25f);
        int stack = 0;
        foreach (var contact in _drones)
        {
            if (contact.CellColumn < 0 || contact.CellRow < 0)
                continue;
            float x = (contact.CellColumn + 0.5f) / 12f;
            float y = (contact.CellRow + 0.5f) / 12f;
            float z = contact.Domain.Equals("sea", StringComparison.OrdinalIgnoreCase) ? 0.16f
                : contact.Domain.Equals("land", StringComparison.OrdinalIgnoreCase) ? 0.5f
                : 0.84f;
            var spot = Project(x, y, z);
            var ground = Project(x, y, 0.02f);
            float labelY = oy - scale * 0.9f + stack * 22f;
            _ring.Alpha = 120;
            canvas.DrawLine(ground.X, ground.Y, spot.X, spot.Y, _ring);
            canvas.DrawLine(spot.X, spot.Y, railX - 6, labelY, _ring);
            canvas.DrawCircle(spot.X, spot.Y, contact.Pinned ? 7 : 5, contact.Pinned ? _blip : _sweep);
            string space = contact.Domain.Equals("sea", StringComparison.OrdinalIgnoreCase) ? "SEA"
                : contact.Domain.Equals("land", StringComparison.OrdinalIgnoreCase) ? "GROUND"
                : "AIR";
            string reading = contact.Pinned ? "1.00" : "0.62";
            canvas.DrawText($"{AirframeSketch.Mark(contact.Kind)} {space} {reading}", railX, labelY + 6, _text);
            stack++;
        }

        _text.TextSize = 32;
        _dim.TextSize = 28;
        _ring.Alpha = 255;
        return top + boxHeight + 8;
    }

    private void DrawSchematic(Canvas canvas, float width, float top, float bottom)
    {
        canvas.DrawText($"Wi-Fi hidden {_hiddenWifi}    portals hidden {_hiddenPortals}    mesh hidden {_hiddenMesh}", 24, top + 28, _dim);
        if (_drones.Count == 0)
        {
            canvas.DrawText("Ordinary Wi-Fi, portals, and ground mesh stay off this board.", 24, top + 68, _dim);
            return;
        }

        var model = _drones[0];
        var military = model.Military ? "military " : "";
        canvas.DrawText($"{military}{model.Kind}  {model.Name}", 24, top + 64, _text);
        canvas.DrawText($"{model.Why}    {model.ApId}", 24, top + 98, _dim);
        canvas.DrawText("A bright cell is pinned. The ring is the ping. The drawing turns once every 18 seconds.", 24, top + 130, _dim);

        float spin = (DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond % AirframeSketch.RevolutionMilliseconds) / (float)AirframeSketch.RevolutionMilliseconds;
        float ox = width / 2f;
        float oy = top + 150 + Math.Max(40, (bottom - top - 160) / 2f);
        float scale = Math.Min(width, bottom - top) * 0.22f;
        foreach (var line in AirframeSketch.For(model.Kind, model.Rotors))
        {
            var (x1, y1) = AirframeSketch.Turn(line.X1, line.Y1, spin);
            var (x2, y2) = AirframeSketch.Turn(line.X2, line.Y2, spin);
            canvas.DrawLine(ox + x1 * scale, oy + y1 * scale, ox + x2 * scale, oy + y2 * scale, _sketch);
        }
    }
}

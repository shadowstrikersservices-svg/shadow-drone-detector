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
    private readonly Paint _heat = new() { Color = Color.ParseColor("#E10600"), AntiAlias = true };
    private readonly Paint _decimal = new() { Color = Color.ParseColor("#FFFFFF"), TextSize = 18, AntiAlias = true };
    private readonly Paint _label = new() { Color = Color.ParseColor("#E10600"), TextSize = 28, AntiAlias = true };

    private IReadOnlyList<DroneModel> _drones = [];
    private IReadOnlyList<RadarSpace> _spaces = [];
    private double[] _cells = [];
    private int _hiddenWifi;
    private int _hiddenPortals;
    private int _hiddenMesh;
    private bool _ticking;

    public RadarView(global::Android.Content.Context context) : base(context)
    {
        _ring.SetStyle(Paint.Style.Stroke);
        _sweep.SetStyle(Paint.Style.Stroke);
        _sketch.SetStyle(Paint.Style.Stroke);
        _heat.SetStyle(Paint.Style.Fill);
        SetBackgroundColor(Color.ParseColor("#000000"));
    }

    public void SetPicture(RadarPicture picture)
    {
        _drones = picture.Drones;
        _spaces = picture.Spaces;
        _cells = picture.Cells;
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
        float grid = Math.Max(180, width - 96);
        int height = (int)(24 + 3 * (40 + grid + 28) + 220);
        SetMeasuredDimension(width, height);
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float bottom = DrawMatrix(canvas, Width);
        DrawSchematic(canvas, Width, bottom, Height - 16);
    }

    private float DrawMatrix(Canvas canvas, float width)
    {
        IReadOnlyList<RadarSpace> spaces = _spaces.Count > 0
            ? _spaces
            : new[] { new RadarSpace { Name = "airspace", Domain = "air", Cells = _cells } };
        float left = 12;
        float top = 8;
        float grid = Math.Max(180, width - 96);
        float cell = grid / 12f;
        float boxHeight = 8 + spaces.Count * (40 + grid + 28);
        _ring.Alpha = 255;
        canvas.DrawRect(left, top, width - 12, top + boxHeight, _ring);
        canvas.DrawText("MATRIX", left + 16, top + 28, _label);
        float sweep = (DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond % SweepMs) / (float)SweepMs * 360f;
        double radians = sweep * Math.PI / 180.0;
        float cursor = top + 36;
        foreach (var space in spaces)
        {
            canvas.DrawText(space.Name.ToUpperInvariant(), left + 56, cursor + 24, _label);
            float originX = left + 48;
            float originY = cursor + 32;
            for (int n = 0; n < 12; n++)
            {
                string dec = (n / 10.0).ToString("0.0");
                canvas.DrawText(dec, originX + n * cell + 2, originY + grid + 18, _dim);
                canvas.DrawText(dec, originX - 36, originY + n * cell + cell - 4, _dim);
            }

            _ring.Alpha = 180;
            for (int row = 0; row < 12; row++)
            {
                for (int column = 0; column < 12; column++)
                {
                    float x = originX + column * cell;
                    float y = originY + row * cell;
                    double score = space.Cells.Length == 144 ? space.Cells[row * 12 + column] : 0;
                    if (score >= 0.9)
                        canvas.DrawRect(x + 1, y + 1, x + cell - 1, y + cell - 1, _blip);
                    else if (score > 0.05)
                    {
                        _heat.Alpha = (int)(50 + score * 150);
                        canvas.DrawRect(x + 1, y + 1, x + cell - 1, y + cell - 1, _heat);
                    }

                    canvas.DrawRect(x, y, x + cell, y + cell, _ring);
                    if (score > 0.05)
                        canvas.DrawText(score.ToString("0.00"), x + 2, y + cell / 2f + 6, _decimal);
                }
            }

            float cx = originX + grid / 2f;
            float cy = originY + grid / 2f;
            canvas.DrawLine(cx, cy, cx + grid / 2f * (float)Math.Sin(radians), cy - grid / 2f * (float)Math.Cos(radians), _sweep);
            foreach (var contact in _drones)
            {
                if (!string.Equals(contact.Domain, space.Domain, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (contact.CellColumn < 0 || contact.CellRow < 0)
                    continue;
                canvas.DrawText(AirframeSketch.Mark(contact.Kind), originX + contact.CellColumn * cell + 4, originY + contact.CellRow * cell + 18, _text);
            }

            cursor += 40 + grid + 28;
        }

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

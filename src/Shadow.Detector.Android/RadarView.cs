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

    private IReadOnlyList<DroneModel> _drones = [];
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

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float width = Width;
        float board = Math.Min(width - 32, Height * 0.48f);
        float left = (width - board) / 2f;
        float top = 16;
        DrawRadar(canvas, left, top, board);
        DrawSchematic(canvas, width, top + board + 16, Height - 16);
    }

    private void DrawRadar(Canvas canvas, float left, float top, float board)
    {
        const int grid = 12;
        float cell = board / grid;
        float cx = left + board / 2f;
        float cy = top + board / 2f;
        _ring.Alpha = 180;
        for (int row = 0; row < grid; row++)
        {
            for (int column = 0; column < grid; column++)
            {
                float x = left + column * cell;
                float y = top + row * cell;
                double score = _cells.Length == grid * grid ? _cells[row * grid + column] : 0;
                if (score >= 0.9)
                    canvas.DrawRect(x + 2, y + 2, x + cell - 2, y + cell - 2, _blip);
                else if (score > 0.05)
                {
                    _heat.Alpha = (int)(50 + score * 150);
                    canvas.DrawRect(x + 2, y + 2, x + cell - 2, y + cell - 2, _heat);
                }

                canvas.DrawRect(x, y, x + cell, y + cell, _ring);
            }
        }

        float sweep = (DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond % SweepMs) / (float)SweepMs * 360f;
        double radians = sweep * Math.PI / 180.0;
        canvas.DrawLine(cx, cy, cx + board / 2f * (float)Math.Sin(radians), cy - board / 2f * (float)Math.Cos(radians), _sweep);

        foreach (var contact in _drones)
        {
            if (contact.CellColumn < 0 || contact.CellRow < 0)
                continue;
            canvas.DrawText(
                AirframeSketch.Mark(contact.Kind),
                left + contact.CellColumn * cell + 4,
                top + contact.CellRow * cell + cell - 6,
                _dim);
        }

        canvas.DrawText(
            _drones.Count == 0 ? "No contacts" : $"{_drones.Count} contact{(_drones.Count == 1 ? "" : "s")}",
            24,
            top + board + 22,
            _text);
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

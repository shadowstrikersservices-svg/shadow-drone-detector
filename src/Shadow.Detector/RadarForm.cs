#if WINDOWS
using Shadow.Acoustic;

namespace Shadow.Detector;

public static class RadarHost
{
    private static RadarForm? _form;
    private static readonly ManualResetEventSlim Ready = new(false);

    public static void Open()
    {
        if (_form != null)
            return;

        var thread = new Thread(() =>
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            _form = new RadarForm();
            Ready.Set();
            Application.Run(_form);
        })
        {
            IsBackground = true,
            Name = "shadow-radar"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Ready.Wait(TimeSpan.FromSeconds(5));
    }

    public static void Show(RadarPicture picture)
    {
        var form = _form;
        if (form == null || form.IsDisposed)
            return;

        form.BeginInvoke(() => form.SetPicture(picture));
    }
}

sealed class RadarForm : Form
{
    private const int SweepMs = 4_000;

    private RadarPicture _picture = new()
    {
        Drones = [],
        HiddenWifi = 0,
        HiddenPortals = 0
    };

    public RadarForm()
    {
        Text = "Shadow Striker Services radar";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1080, 860);
        BackColor = Color.FromArgb(0, 0, 0);
        DoubleBuffered = true;
        var timer = new System.Windows.Forms.Timer { Interval = 33 };
        timer.Tick += (_, _) => Invalidate();
        timer.Start();
    }

    public void SetPicture(RadarPicture picture)
    {
        _picture = picture;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var canvas = e.Graphics;
        canvas.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var ring = new Pen(Color.FromArgb(184, 184, 184), 2);
        using var sweep = new Pen(Color.FromArgb(242, 242, 242), 3);
        using var blip = new SolidBrush(Color.FromArgb(225, 6, 0));
        using var sketch = new Pen(Color.FromArgb(255, 255, 255), 3);
        using var title = new SolidBrush(Color.FromArgb(255, 255, 255));
        using var dim = new SolidBrush(Color.FromArgb(138, 138, 138));
        using var font = new Font("Segoe UI", 11f);
        using var small = new Font("Segoe UI", 9f);

        IReadOnlyList<RadarSpace> spaces = _picture.Spaces.Count > 0
            ? _picture.Spaces
            : new[] { new RadarSpace { Name = "airspace", Domain = "air", Cells = _picture.Cells } };
        using var boxPen = new Pen(Color.FromArgb(184, 184, 184), 2);
        using var heat = new SolidBrush(Color.FromArgb(90, 225, 6, 0));
        using var decimalFont = new Font("Segoe UI", 7f);
        float boxLeft = 16;
        float boxTop = 12;
        float boxWidth = ClientSize.Width - 32;
        float gap = 18;
        float axis = 28;
        float gridWidth = (boxWidth - 16 - gap * (spaces.Count - 1) - axis * spaces.Count) / spaces.Count;
        float cell = gridWidth / RadarGrid.Size;
        float boxHeight = 36 + gridWidth + 22;
        canvas.DrawRectangle(boxPen, boxLeft, boxTop, boxWidth, boxHeight);

        float sweepAngle = (Environment.TickCount64 % SweepMs) / (float)SweepMs * 360f;
        double sweepRadians = sweepAngle * Math.PI / 180.0;
        for (int index = 0; index < spaces.Count; index++)
        {
            var space = spaces[index];
            float originX = boxLeft + 8 + axis + index * (gridWidth + axis + gap);
            float originY = boxTop + 28;
            canvas.DrawString(space.Name.ToUpperInvariant(), small, blip, originX, boxTop + 8);
            for (int n = 0; n < RadarGrid.Size; n++)
            {
                string dec = (n / 10.0).ToString("0.0");
                canvas.DrawString(dec, decimalFont, dim, originX + n * cell + 1, originY + gridWidth + 1);
                canvas.DrawString(dec, decimalFont, dim, originX - 24, originY + n * cell + 1);
            }

            for (int row = 0; row < RadarGrid.Size; row++)
            {
                for (int column = 0; column < RadarGrid.Size; column++)
                {
                    float x = originX + column * cell;
                    float y = originY + row * cell;
                    double score = space.Cells.Length == RadarGrid.Size * RadarGrid.Size ? space.Cells[row * RadarGrid.Size + column] : 0;
                    if (score >= 0.9)
                        canvas.FillRectangle(blip, x + 1, y + 1, cell - 2, cell - 2);
                    else if (score > 0.05)
                    {
                        heat.Color = Color.FromArgb((int)(70 + score * 110), 225, 6, 0);
                        canvas.FillRectangle(heat, x + 1, y + 1, cell - 2, cell - 2);
                    }

                    canvas.DrawRectangle(ring, x, y, cell, cell);
                    if (score > 0.05)
                        canvas.DrawString(score.ToString("0.00"), decimalFont, title, x + 2, y + cell / 2f - 6);
                }
            }

            float cx = originX + gridWidth / 2f;
            float cy = originY + gridWidth / 2f;
            canvas.DrawLine(sweep, cx, cy, cx + gridWidth / 2f * (float)Math.Sin(sweepRadians), cy - gridWidth / 2f * (float)Math.Cos(sweepRadians));
            foreach (var contact in _picture.Drones)
            {
                if (!string.Equals(contact.Domain, space.Domain, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (contact.CellColumn < 0 || contact.CellRow < 0)
                    continue;
                canvas.DrawString(AirframeSketch.Mark(contact.Kind), small, title, originX + contact.CellColumn * cell + 2, originY + contact.CellRow * cell + 1);
            }
        }

        float textY = boxTop + boxHeight + 16;
        var drones = _picture.Drones;
        string count = drones.Count == 0 ? "No contacts" : $"{drones.Count} contact{(drones.Count == 1 ? "" : "s")}";
        canvas.DrawString(count, font, title, 24, textY);
        canvas.DrawString($"Wi-Fi hidden {_picture.HiddenWifi}    portals hidden {_picture.HiddenPortals}    mesh hidden {_picture.HiddenMesh}", small, dim, 24, textY + 28);
        if (drones.Count == 0)
        {
            canvas.DrawString("Ordinary Wi-Fi, portals, and ground mesh stay off this board.", small, dim, 24, textY + 52);
            return;
        }

        var model = drones[0];
        var military = model.Military ? "military " : "";
        canvas.DrawString($"{military}{model.Kind}  {model.Name}", font, title, 24, textY + 56);
        canvas.DrawString($"{model.Why}    {model.ApId}", small, dim, 24, textY + 82);
        canvas.DrawString("A bright cell is pinned. The ring is the ping. The drawing turns once every 18 seconds.", small, dim, 24, textY + 104);

        float spin = (Environment.TickCount64 % AirframeSketch.RevolutionMilliseconds) / (float)AirframeSketch.RevolutionMilliseconds;
        float ox = ClientSize.Width / 2f;
        float oy = textY + 200;
        float scale = 56;
        foreach (var line in AirframeSketch.For(model.Kind, model.Rotors))
        {
            var (x1, y1) = AirframeSketch.Turn(line.X1, line.Y1, spin);
            var (x2, y2) = AirframeSketch.Turn(line.X2, line.Y2, spin);
            canvas.DrawLine(sketch, ox + x1 * scale, oy + y1 * scale, ox + x2 * scale, oy + y2 * scale);
        }
    }
}
#endif

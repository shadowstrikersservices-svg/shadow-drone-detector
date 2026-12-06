#if WINDOWS
using Shadow.Acoustic;

namespace Shadow.Detector;

public static class RadarHost
{
    private static RadarForm? _form;

    public static void Run(Func<CancellationToken, Task> session)
    {
        var thread = new Thread(() =>
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var cancel = new CancellationTokenSource();
            _form = new RadarForm();
            _form.FormClosed += (_, _) => cancel.Cancel();
            _form.Shown += (_, _) =>
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await session(cancel.Token);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception ex)
                    {
                        var form = _form;
                        if (form == null || form.IsDisposed)
                            return;

                        try
                        {
                            form.BeginInvoke(() => form.ShowFault(ex.Message));
                        }
                        catch (InvalidOperationException)
                        {
                        }
                    }
                });
            };
            Application.Run(_form);
        })
        {
            IsBackground = false,
            Name = "shadow-radar"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }

    public static void Show(RadarPicture picture)
    {
        var form = _form;
        if (form == null || form.IsDisposed)
            return;

        try
        {
            form.BeginInvoke(() => form.SetPicture(picture));
        }
        catch (InvalidOperationException)
        {
        }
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
        ClientSize = new Size(980, 1080);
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

    public void ShowFault(string message)
    {
        var label = new Label
        {
            Text = message,
            ForeColor = Color.White,
            BackColor = Color.FromArgb(225, 6, 0),
            Dock = DockStyle.Top,
            Height = 56,
            Padding = new Padding(12, 8, 12, 8)
        };
        Controls.Add(label);
        label.BringToFront();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var canvas = e.Graphics;
        canvas.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var echoPen = new Pen(Color.FromArgb(225, 6, 0), 2);
        using var sweep = new Pen(Color.FromArgb(242, 242, 242), 3);
        using var blip = new SolidBrush(Color.FromArgb(225, 6, 0));
        using var sketch = new Pen(Color.FromArgb(255, 255, 255), 3);
        using var title = new SolidBrush(Color.FromArgb(255, 255, 255));
        using var dim = new SolidBrush(Color.FromArgb(138, 138, 138));
        using var font = new Font("Segoe UI", 11f);
        using var small = new Font("Segoe UI", 9f);

        using var boxPen = new Pen(Color.FromArgb(184, 184, 184), 2);
        using var faint = new Pen(Color.FromArgb(90, 184, 184, 184), 1);
        using var innerPen = new Pen(Color.FromArgb(140, 242, 242, 242), 1);
        using var gridPen = new Pen(Color.FromArgb(70, 184, 184, 184), 1);
        using var layerPen = new Pen(Color.FromArgb(110, 225, 6, 0), 1);
        using var decimalFont = new Font("Segoe UI", 8f);
        float scale = 200f;
        float ox = ClientSize.Width * 0.40f;
        float oy = 390f;
        PointF Project(float x, float y, float z) => new(
            ox + (x - y) * 0.8660254f * scale,
            oy + (x + y) * 0.5f * scale - z * scale);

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

        canvas.DrawRectangle(boxPen, 16, 12, ClientSize.Width - 32, 640);
        canvas.DrawString("4D BOX", small, blip, 28, 20);
        for (int i = 0; i < 8; i++)
        {
            for (int bit = 1; bit <= 4; bit *= 2)
            {
                int j = i | bit;
                if (j == i)
                    continue;
                canvas.DrawLine(boxPen, outer[i], outer[j]);
                canvas.DrawLine(innerPen, inner[i], inner[j]);
            }

            canvas.DrawLine(faint, outer[i], inner[i]);
        }

        for (int n = 0; n <= 11; n++)
        {
            float t = n / 11f;
            canvas.DrawLine(gridPen, Project(t, 0, 0), Project(t, 1, 0));
            canvas.DrawLine(gridPen, Project(0, t, 0), Project(1, t, 0));
            if (n % 2 != 0 && n != 11)
                continue;
            string dec = (n / 10.0).ToString("0.0");
            var xl = Project(t, -0.08f, 0);
            var yl = Project(-0.08f, t, 0);
            canvas.DrawString(dec, decimalFont, dim, xl.X - 12, xl.Y - 6);
            canvas.DrawString(dec, decimalFont, dim, yl.X - 16, yl.Y - 6);
        }

        foreach (var (name, z) in new[] { ("SEA", 0.16f), ("GROUND", 0.5f), ("AIR", 0.84f) })
        {
            canvas.DrawLine(layerPen, Project(0, 0, z), Project(1, 0, z));
            canvas.DrawLine(layerPen, Project(1, 0, z), Project(1, 1, z));
            canvas.DrawLine(layerPen, Project(1, 1, z), Project(0, 1, z));
            canvas.DrawLine(layerPen, Project(0, 1, z), Project(0, 0, z));
            var label = Project(0, 1, z);
            canvas.DrawString(name, small, blip, label.X - 78, label.Y - 8);
        }

        canvas.DrawString("X", small, title, Project(0.5f, -0.18f, 0).X - 6, Project(0.5f, -0.18f, 0).Y);
        canvas.DrawString("Y", small, title, Project(-0.18f, 0.5f, 0).X - 8, Project(-0.18f, 0.5f, 0).Y);
        canvas.DrawString("Z", small, title, Project(0, -0.02f, 1.1f).X - 6, Project(0, -0.02f, 1.1f).Y);
        canvas.DrawString("W", small, title, Project(0.22f, 0.22f, 0.9f).X - 8, Project(0.22f, 0.22f, 0.9f).Y - 8);

        float radius = Math.Min(0.47f, (float)(_picture.EchoRangeMeters.GetValueOrDefault() / 257.25) * 0.5f);
        PointF? previous = null;
        for (int step = 0; step <= 64; step++)
        {
            double a = step / 64.0 * Math.PI * 2;
            var point = Project(0.5f + radius * (float)Math.Sin(a), 0.5f - radius * (float)Math.Cos(a), 0.02f);
            if (previous is PointF from)
                canvas.DrawLine(echoPen, from, point);
            previous = point;
        }

        double sweepRadians = (Environment.TickCount64 % SweepMs) / (double)SweepMs * Math.PI * 2;
        var floor = Project(0.5f, 0.5f, 0);
        var tip = Project(0.5f + 0.5f * (float)Math.Sin(sweepRadians), 0.5f - 0.5f * (float)Math.Cos(sweepRadians), 0);
        var raised = Project(0.5f + 0.5f * (float)Math.Sin(sweepRadians), 0.5f - 0.5f * (float)Math.Cos(sweepRadians), 1);
        canvas.DrawLine(sweep, floor, tip);
        canvas.DrawLine(sweep, tip, raised);

        float railX = ox + scale * 1.2f;
        int stack = 0;
        foreach (var contact in _picture.Drones)
        {
            if (contact.CellColumn < 0 || contact.CellRow < 0)
                continue;
            float x = (contact.CellColumn + 0.5f) / 12f;
            float y = (contact.CellRow + 0.5f) / 12f;
            float z = SpaceHeight(contact.Domain);
            var spot = Project(x, y, z);
            float labelY = oy - scale * 0.95f + stack * 22f;
            canvas.DrawLine(faint, Project(x, y, 0.02f), spot);
            canvas.DrawLine(faint, spot, new PointF(railX - 8, labelY + 8));
            canvas.FillEllipse(contact.Pinned ? blip : title, spot.X - 4, spot.Y - 4, 8, 8);
            string reading = contact.Pinned ? "1.00" : "0.62";
            canvas.DrawString($"{AirframeSketch.Mark(contact.Kind)} {SpaceWord(contact.Domain)} {reading}", small, title, railX, labelY);
            stack++;
        }

        float textY = 670;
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
        float sketchX = ClientSize.Width / 2f;
        float sketchY = textY + 200;
        float sketchScale = 56;
        foreach (var line in AirframeSketch.For(model.Kind, model.Rotors))
        {
            var (x1, y1) = AirframeSketch.Turn(line.X1, line.Y1, spin);
            var (x2, y2) = AirframeSketch.Turn(line.X2, line.Y2, spin);
            canvas.DrawLine(sketch, sketchX + x1 * sketchScale, sketchY + y1 * sketchScale, sketchX + x2 * sketchScale, sketchY + y2 * sketchScale);
        }
    }

    private static float SpaceHeight(string domain)
    {
        if (domain.Equals("sea", StringComparison.OrdinalIgnoreCase))
            return 0.16f;
        if (domain.Equals("land", StringComparison.OrdinalIgnoreCase))
            return 0.5f;
        return 0.84f;
    }

    private static string SpaceWord(string domain)
    {
        if (domain.Equals("sea", StringComparison.OrdinalIgnoreCase))
            return "SEA";
        if (domain.Equals("land", StringComparison.OrdinalIgnoreCase))
            return "GROUND";
        return "AIR";
    }
}
#endif

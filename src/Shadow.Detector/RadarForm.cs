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

    public static void ShowRoute(string route)
    {
        var form = _form;
        if (form == null || form.IsDisposed || string.IsNullOrWhiteSpace(route))
            return;

        try
        {
            form.BeginInvoke(() => form.SetRoute(route));
        }
        catch (InvalidOperationException)
        {
        }
    }

    public static void ShowFault(string message)
    {
        var form = _form;
        if (form == null || form.IsDisposed || string.IsNullOrWhiteSpace(message))
            return;

        try
        {
            form.BeginInvoke(() => form.ShowFault(message));
        }
        catch (InvalidOperationException)
        {
        }
    }

    public static void ClearFault()
    {
        var form = _form;
        if (form == null || form.IsDisposed)
            return;

        try
        {
            form.BeginInvoke(() => form.ClearFault());
        }
        catch (InvalidOperationException)
        {
        }
    }

    public static double PingSpeed
    {
        get
        {
            var form = _form;
            return form == null || form.IsDisposed ? AcousticSensor.DefaultPingSpeed : form.PingSpeed;
        }
    }

    public static double EchoSensitivity
    {
        get
        {
            var form = _form;
            return form == null || form.IsDisposed ? 0.55 : form.EchoSensitivity;
        }
    }
}

sealed class RadarForm : Form
{
    private string _route = "AUX speaker and mic jack, shared with other tools";
    private float _pingSpeed = (float)AcousticSensor.DefaultPingSpeed;
    private float _echoSensitivity = 0.55f;
    private Rectangle _speedBar;
    private Rectangle _senseBar;
    private int _drag;
    private Label? _fault;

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
        ClientSize = new Size(1180, 980);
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

    public void SetRoute(string route)
    {
        _route = route;
        Invalidate();
    }

    public void ShowFault(string message)
    {
        if (_fault == null || _fault.IsDisposed)
        {
            _fault = new Label
            {
                ForeColor = Color.White,
                BackColor = Color.FromArgb(225, 6, 0),
                Dock = DockStyle.Top,
                Height = 56,
                Padding = new Padding(12, 8, 12, 8)
            };
            Controls.Add(_fault);
        }

        _fault.Text = message;
        _fault.Visible = true;
        _fault.BringToFront();
    }

    public void ClearFault()
    {
        if (_fault != null)
            _fault.Visible = false;
    }

    public double PingSpeed => _pingSpeed;

    public double EchoSensitivity => _echoSensitivity;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _drag = BarHit(e.Location);
        if (_drag == 0)
            return;

        ApplyBar(e.X);
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drag == 0 || e.Button != MouseButtons.Left)
            return;

        ApplyBar(e.X);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _drag = 0;
        Capture = false;
    }

    private int BarHit(Point point)
    {
        if (Rectangle.Inflate(_speedBar, 4, 10).Contains(point))
            return 1;
        if (Rectangle.Inflate(_senseBar, 4, 10).Contains(point))
            return 2;
        return 0;
    }

    private void ApplyBar(int x)
    {
        var bar = _drag == 1 ? _speedBar : _senseBar;
        float value = bar.Width <= 0 ? 0 : Math.Clamp((x - bar.X) / (float)bar.Width, 0f, 1f);
        if (_drag == 1)
            _pingSpeed = value;
        else
            _echoSensitivity = value;
        Invalidate();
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
        float scale = 168f;
        float ox = ClientSize.Width * 0.30f;
        float oy = 360f;
        const int turnMs = 16_000;
        double turn = (Environment.TickCount64 % turnMs) / (double)turnMs * Math.PI * 2;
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

        canvas.DrawRectangle(boxPen, 16, 12, ClientSize.Width - 32, 640);
        canvas.DrawString("5D BOX", small, blip, 28, 20);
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

        for (int n = 0; n <= 11; n += 2)
        {
            float t = n / 11f;
            canvas.DrawLine(gridPen, Project(t, 0, 0), Project(t, 0, 1));
            canvas.DrawLine(gridPen, Project(0, t, 0), Project(0, t, 1));
            canvas.DrawLine(gridPen, Project(t, 1, 0), Project(t, 1, 1));
            canvas.DrawLine(gridPen, Project(1, t, 0), Project(1, t, 1));
            canvas.DrawLine(gridPen, Project(t, 0, 1), Project(t, 1, 1));
            canvas.DrawLine(gridPen, Project(0, t, 1), Project(1, t, 1));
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

        int sweepMs = Math.Max(200, AcousticSensor.SweepMilliseconds(_pingSpeed));
        double sweepRadians = (Environment.TickCount64 % sweepMs) / (double)sweepMs * Math.PI * 2;
        var floor = Project(0.5f, 0.5f, 0);
        var crown = Project(0.5f, 0.5f, 1);
        float sx = 0.5f + 0.5f * (float)Math.Sin(sweepRadians);
        float sy = 0.5f - 0.5f * (float)Math.Cos(sweepRadians);
        var tip = Project(sx, sy, 0);
        var raised = Project(sx, sy, 1);
        canvas.DrawLine(sweep, floor, tip);
        canvas.DrawLine(sweep, tip, raised);
        canvas.DrawLine(sweep, raised, crown);
        canvas.DrawString("V", small, title, raised.X + 8, raised.Y - 8);

        DrawContactCards(canvas, Project, blip, title, dim, small);
        float textY = 670;
        var drones = _picture.Drones;
        string count = drones.Count == 0 ? "No contacts" : $"{drones.Count} contact{(drones.Count == 1 ? "" : "s")}";
        canvas.DrawString(count, font, title, 24, textY);
        canvas.DrawString($"Wi-Fi hidden {_picture.HiddenWifi}    portals hidden {_picture.HiddenPortals}    mesh hidden {_picture.HiddenMesh}", small, dim, 24, textY + 28);
        if (drones.Count == 0)
        {
            canvas.DrawString("Ordinary Wi-Fi, portals, and ground mesh stay off this board.", small, dim, 24, textY + 52);
            DrawRoute(canvas, small, dim);
            return;
        }

        var model = drones[0];
        var military = model.Military ? "military " : "";
        canvas.DrawString($"{military}{model.Kind}  {model.Name}", font, title, 24, textY + 56);
        canvas.DrawString($"{model.Why}    {model.ApId}", small, dim, 24, textY + 82);
        canvas.DrawString("5D matrix box. V turns through the grid. The picture sits beside the detection.", small, dim, 24, textY + 104);
        DrawRoute(canvas, small, dim);

        float spin = (Environment.TickCount64 % AirframeSketch.RevolutionMilliseconds) / (float)AirframeSketch.RevolutionMilliseconds;
        float sketchX = 210f;
        float sketchY = textY + 168;
        float sketchScale = 36;
        foreach (var line in AirframeSketch.For(model.Kind, model.Rotors))
        {
            var (x1, y1) = AirframeSketch.Turn(line.X1, line.Y1, spin);
            var (x2, y2) = AirframeSketch.Turn(line.X2, line.Y2, spin);
            canvas.DrawLine(sketch, sketchX + x1 * sketchScale, sketchY + y1 * sketchScale, sketchX + x2 * sketchScale, sketchY + y2 * sketchScale);
        }
    }

    private void DrawRoute(Graphics canvas, Font font, Brush brush)
    {
        DrawBars(canvas, font, brush);
        if (!string.IsNullOrWhiteSpace(_route))
            canvas.DrawString(_route, font, brush, 24, ClientSize.Height - 24);
    }

    private void DrawBars(Graphics canvas, Font font, Brush dim)
    {
        using var track = new SolidBrush(Color.FromArgb(40, 184, 184, 184));
        using var fill = new SolidBrush(Color.FromArgb(225, 6, 0));
        using var knob = new SolidBrush(Color.FromArgb(242, 242, 242));
        using var label = new SolidBrush(Color.FromArgb(255, 255, 255));
        double seconds = AcousticSensor.PingInterval(_pingSpeed).TotalSeconds;
        DrawOneBar(canvas, font, dim, label, track, fill, knob, "SPEED", $"{seconds:0.0} s", _pingSpeed, ClientSize.Height - 96, ref _speedBar);
        DrawOneBar(canvas, font, dim, label, track, fill, knob, "ECHO SENSITIVITY", $"{_echoSensitivity * 100:0}%", _echoSensitivity, ClientSize.Height - 58, ref _senseBar);
        canvas.DrawString("Mic gain stays on the jack.", font, dim, 470, ClientSize.Height - 78);
    }

    private static void DrawOneBar(
        Graphics canvas,
        Font font,
        Brush dim,
        Brush label,
        Brush track,
        Brush fill,
        Brush knob,
        string name,
        string readout,
        float value,
        int top,
        ref Rectangle bar)
    {
        canvas.DrawString(name, font, dim, 24, top - 16);
        canvas.DrawString(readout, font, label, 210, top - 16);
        bar = new Rectangle(24, top, 420, 12);
        canvas.FillRectangle(track, bar);
        int filled = (int)Math.Round(bar.Width * Math.Clamp(value, 0f, 1f));
        if (filled > 0)
            canvas.FillRectangle(fill, bar.X, bar.Y, filled, bar.Height);
        int knobX = bar.X + filled;
        canvas.FillEllipse(knob, knobX - 6, bar.Y - 3, 14, 18);
    }

    private void DrawContactCards(Graphics canvas, Func<float, float, float, PointF> project, Brush accent, Brush title, Brush dim, Font font)
    {
        float cardX = ClientSize.Width - 372f;
        float cardY = 36f;
        const float cardW = 348f;
        const float cardH = 112f;
        using var cardPen = new Pen(Color.FromArgb(184, 184, 184), 1);
        using var cardFill = new SolidBrush(Color.FromArgb(255, 0, 0, 0));
        int shown = 0;
        foreach (var contact in _picture.Drones)
        {
            if (cardY + cardH > 648)
            {
                canvas.DrawString($"+{_picture.Drones.Count - shown} more beside the box", font, dim, cardX, cardY);
                break;
            }

            if (contact.CellColumn >= 0 && contact.CellRow >= 0)
            {
                float x = (contact.CellColumn + 0.5f) / 12f;
                float y = (contact.CellRow + 0.5f) / 12f;
                var spot = project(x, y, SpaceHeight(contact.Domain));
                canvas.DrawLine(cardPen, spot, new PointF(cardX, cardY + 36));
                canvas.FillEllipse(contact.Pinned ? accent : title, spot.X - 4, spot.Y - 4, 8, 8);
            }

            canvas.FillRectangle(cardFill, cardX, cardY, cardW, cardH);
            canvas.DrawRectangle(cardPen, cardX, cardY, cardW, cardH);
            var photo = ContactPhotos.For(contact.Kind);
            var photoRect = new RectangleF(cardX + 8, cardY + 16, 120, 80);
            if (photo != null)
                canvas.DrawImage(photo, photoRect);
            else
                canvas.DrawRectangle(cardPen, photoRect.X, photoRect.Y, photoRect.Width, photoRect.Height);

            float textX = cardX + 136;
            string word = DroneRadar.PictureWord(contact.Kind);
            if (contact.Military)
                word = "military " + word;
            string pin = contact.Pinned ? "pinned  1.00" : "radio  0.62";
            var (ssid, bssid) = SplitAp(contact.ApId);
            string range = contact.RangeMeters is double meters ? $"{meters:0} m" : "range open";
            canvas.DrawString($"{word}   {pin}", font, accent, textX, cardY + 8);
            canvas.DrawString(ssid, font, title, textX, cardY + 28);
            canvas.DrawString(string.IsNullOrWhiteSpace(bssid) ? "no bssid" : bssid, font, dim, textX, cardY + 48);
            canvas.DrawString($"{contact.Signal} dBm    {range}", font, title, textX, cardY + 68);
            string space = contact.Kind == "submarine" ? "SUB" : SpaceWord(contact.Domain);
            canvas.DrawString($"{space}    {contact.Why}", font, dim, textX, cardY + 88);
            cardY += cardH + 8;
            shown++;
        }
    }

    private static (string Ssid, string Bssid) SplitAp(string apId)
    {
        var parts = apId.Split("  ", 2, StringSplitOptions.TrimEntries);
        return parts.Length == 2 ? (parts[0], parts[1]) : (apId, "");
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

static class ContactPhotos
{
    private static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static Bitmap? For(string kind)
    {
        string file = DroneRadar.PhotoFile(kind);
        if (Cache.TryGetValue(file, out var ready))
            return ready;

        Bitmap? bitmap = null;
        var stream = typeof(RadarForm).Assembly.GetManifestResourceStream("images." + file);
        if (stream != null)
        {
            using (stream)
            using (var raw = new Bitmap(stream))
                bitmap = new Bitmap(raw);
        }

        Cache[file] = bitmap;
        return bitmap;
    }
}
#endif

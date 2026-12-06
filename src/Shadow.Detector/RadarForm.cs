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
        ClientSize = new Size(1600, 980);
        BackColor = Color.FromArgb(0, 0, 0);
        DoubleBuffered = true;
        BuildDetectorPanel();
        BuildTabs();
        var timer = new System.Windows.Forms.Timer { Interval = 33 };
        timer.Tick += (_, _) =>
        {
            if (_localArea != null && Environment.TickCount64 - _localAreaClock > 1000)
            {
                _localAreaClock = Environment.TickCount64;
                _localArea.Text = LocalAreaLine();
            }

            _radar?.Invalidate();
            Invalidate();
        };
        timer.Start();
    }

    private RadarCanvas? _radar;
    private CameraAndRadio? _feeds;
    private Size _paintSize;

    private void BuildTabs()
    {
        var tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Appearance = TabAppearance.Normal
        };
        var radarPage = new TabPage("Radar") { BackColor = Color.Black, ForeColor = Color.White };
        var feedsPage = new TabPage("Camera and radio") { BackColor = Color.Black, ForeColor = Color.White };
        _radar = new RadarCanvas(this);
        radarPage.Controls.Add(_radar);
        if (_detector != null)
        {
            Controls.Remove(_detector);
            radarPage.Controls.Add(_detector);
        }

        _feeds = new CameraAndRadio();
        feedsPage.Controls.Add(_feeds);
        tabs.TabPages.Add(radarPage);
        tabs.TabPages.Add(feedsPage);
        EnableTabDrag(tabs);
        Controls.Add(tabs);
    }

    private void EnableTabDrag(TabControl tabs)
    {
        var dragIndex = -1;
        var start = Point.Empty;
        tabs.MouseDown += (_, e) =>
        {
            dragIndex = TabAt(tabs, e.Location);
            start = e.Location;
        };
        tabs.MouseMove += (_, e) =>
        {
            if (dragIndex < 0 || e.Button != MouseButtons.Left)
                return;

            var over = TabAt(tabs, e.Location);
            if (over >= 0 && over != dragIndex)
            {
                var moving = tabs.TabPages[dragIndex];
                tabs.TabPages.RemoveAt(dragIndex);
                tabs.TabPages.Insert(over, moving);
                tabs.SelectedIndex = over;
                dragIndex = over;
                start = e.Location;
                return;
            }

            if (e.Y > tabs.ItemSize.Height + 28 && Math.Abs(e.Y - start.Y) > 28)
            {
                var moving = tabs.TabPages[dragIndex];
                dragIndex = -1;
                FloatTab(tabs, moving, tabs.PointToScreen(e.Location));
            }
        };
        tabs.MouseUp += (_, _) => dragIndex = -1;
    }

    private void FloatTab(TabControl tabs, TabPage page, Point screen)
    {
        tabs.TabPages.Remove(page);
        var host = new Form
        {
            Text = page.Text,
            BackColor = Color.Black,
            ForeColor = Color.White,
            StartPosition = FormStartPosition.Manual,
            ClientSize = new Size(980, 640),
            Location = new Point(screen.X - 80, screen.Y - 24),
            FormBorderStyle = FormBorderStyle.Sizable
        };
        page.Dock = DockStyle.Fill;
        host.Controls.Add(page);
        host.FormClosed += (_, _) =>
        {
            if (page.IsDisposed || tabs.IsDisposed)
                return;
            host.Controls.Remove(page);
            if (!tabs.TabPages.Contains(page))
                tabs.TabPages.Add(page);
            tabs.SelectedTab = page;
        };
        host.Show(this);
    }

    private static int TabAt(TabControl tabs, Point point)
    {
        for (var i = 0; i < tabs.TabPages.Count; i++)
        {
            if (tabs.GetTabRect(i).Contains(point))
                return i;
        }

        return -1;
    }

    private Panel? _detector;
    private TrackBar? _speedSlider;
    private TrackBar? _senseSlider;
    private Label? _speedReadout;
    private Label? _senseReadout;
    private Label? _remoteIdStat;
    private Label? _activeStat;
    private Label? _closestStat;
    private Label? _videoStat;
    private Label? _messageStat;
    private Label? _bleStat;
    private Label? _wifiStat;
    private Label? _acousticStat;
    private Label? _monitorStat;
    private Label? _sdrStat;
    private Label? _gpsStat;
    private Label? _localArea;
    private long _localAreaClock;
    private string _localWeather = "Looking up this area";
    private string _localEvents = "Looking up events";
    private string _localPlace = "";
    private Button? _alertButton;
    private ListBox? _airspace;
    private ListBox? _feedList;
    private bool _alertsOn;

    private int RadarWidth => Math.Max(640, ClientSize.Width - (_detector?.Width ?? 0));

    private void BuildDetectorPanel()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Right,
            Width = 420,
            BackColor = Color.Black,
            Padding = new Padding(12),
            AutoScroll = true
        };
        var title = new Label
        {
            Text = "DRONE DETECTOR",
            ForeColor = Color.FromArgb(225, 6, 0),
            BackColor = Color.Black,
            Font = new Font("Segoe UI", 14f, FontStyle.Bold),
            AutoSize = false,
            Height = 32,
            Dock = DockStyle.Top
        };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 40,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = Color.Black,
            WrapContents = false
        };
        _alertButton = new Button
        {
            Text = "Alerts: off",
            FlatStyle = FlatStyle.Flat,
            ForeColor = Color.White,
            BackColor = Color.FromArgb(20, 20, 20),
            Width = 120,
            Height = 30
        };
        _alertButton.Click += (_, _) =>
        {
            _alertsOn = !_alertsOn;
            _alertButton.Text = _alertsOn ? "Alerts: on" : "Alerts: off";
        };
        var export = new Button
        {
            Text = "Export",
            FlatStyle = FlatStyle.Flat,
            ForeColor = Color.White,
            BackColor = Color.FromArgb(20, 20, 20),
            Width = 90,
            Height = 30
        };
        export.Click += (_, _) => ExportPicture();
        buttons.Controls.Add(_alertButton);
        buttons.Controls.Add(export);

        var stats = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 210,
            BackColor = Color.Black,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true
        };
        _remoteIdStat = Stat("Remote ID contacts");
        _activeStat = Stat("Active now");
        _closestStat = Stat("Closest contact");
        _videoStat = Stat("Video candidates");
        _messageStat = Stat("Remote ID messages");
        _bleStat = Stat("BLE devices");
        _wifiStat = Stat("Wi-Fi networks");
        _acousticStat = Stat("Acoustic hint");
        foreach (var stat in new[] { _remoteIdStat, _activeStat, _closestStat, _videoStat, _messageStat, _bleStat, _wifiStat, _acousticStat })
            stats.Controls.Add(stat);

        var speed = new Label
        {
            Text = "SPEED",
            ForeColor = Color.FromArgb(184, 184, 184),
            BackColor = Color.Black,
            Dock = DockStyle.Top,
            Height = 18
        };
        _speedReadout = new Label
        {
            Text = "3.0 s",
            ForeColor = Color.White,
            BackColor = Color.Black,
            Dock = DockStyle.Top,
            Height = 18
        };
        _speedSlider = new TrackBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = (int)Math.Round(_pingSpeed * 100f),
            TickFrequency = 10,
            Dock = DockStyle.Top,
            Height = 36,
            BackColor = Color.Black
        };
        _speedSlider.ValueChanged += (_, _) =>
        {
            _pingSpeed = _speedSlider.Value / 100f;
            _speedReadout.Text = $"{AcousticSensor.PingInterval(_pingSpeed).TotalSeconds:0.0} s";
            Invalidate();
        };
        _speedReadout.Text = $"{AcousticSensor.PingInterval(_pingSpeed).TotalSeconds:0.0} s";

        var sense = new Label
        {
            Text = "ECHO SENSITIVITY",
            ForeColor = Color.FromArgb(184, 184, 184),
            BackColor = Color.Black,
            Dock = DockStyle.Top,
            Height = 18
        };
        _senseReadout = new Label
        {
            Text = "mid",
            ForeColor = Color.White,
            BackColor = Color.Black,
            Dock = DockStyle.Top,
            Height = 18
        };
        _senseSlider = new TrackBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = (int)Math.Round(_echoSensitivity * 100f),
            TickFrequency = 10,
            Dock = DockStyle.Top,
            Height = 36,
            BackColor = Color.Black
        };
        _senseSlider.ValueChanged += (_, _) =>
        {
            _echoSensitivity = _senseSlider.Value / 100f;
            _senseReadout.Text = _echoSensitivity < 0.4f ? "tight" : _echoSensitivity > 0.7f ? "open" : "mid";
            Invalidate();
        };

        var status = new Label
        {
            Dock = DockStyle.Top,
            Height = 72,
            ForeColor = Color.FromArgb(184, 184, 184),
            BackColor = Color.Black,
            Text = "Monitor: PC Wi-Fi\nSDR: unplugged\nGPS: off    Mic gain stays on the jack."
        };
        _monitorStat = status;
        _sdrStat = status;
        _gpsStat = status;

        var airLabel = new Label
        {
            Text = "Airspace contacts",
            Dock = DockStyle.Top,
            Height = 18,
            ForeColor = Color.White,
            BackColor = Color.Black
        };
        _airspace = new ListBox
        {
            Dock = DockStyle.Top,
            Height = 120,
            BackColor = Color.Black,
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };
        var feedLabel = new Label
        {
            Text = "Remote ID feed",
            Dock = DockStyle.Top,
            Height = 18,
            ForeColor = Color.White,
            BackColor = Color.Black
        };
        _feedList = new ListBox
        {
            Dock = DockStyle.Top,
            Height = 100,
            BackColor = Color.Black,
            ForeColor = Color.FromArgb(184, 184, 184),
            BorderStyle = BorderStyle.FixedSingle
        };

        // Docked last is at the top. Add from the bottom of the panel upward.
        panel.Controls.Add(_feedList);
        panel.Controls.Add(feedLabel);
        panel.Controls.Add(_airspace);
        panel.Controls.Add(airLabel);
        panel.Controls.Add(status);
        panel.Controls.Add(_senseSlider);
        panel.Controls.Add(_senseReadout);
        panel.Controls.Add(sense);
        panel.Controls.Add(_speedSlider);
        panel.Controls.Add(_speedReadout);
        panel.Controls.Add(speed);
        panel.Controls.Add(stats);
        panel.Controls.Add(buttons);
        _localArea = new Label
        {
            Dock = DockStyle.Top,
            Height = 72,
            ForeColor = Color.White,
            BackColor = Color.Black,
            Text = LocalAreaLine()
        };
        panel.Controls.Add(_localArea);
        panel.Controls.Add(title);
        Shown += (_, _) => _ = RefreshLocalArea();
        Controls.Add(panel);
        _detector = panel;
        SetStat(_remoteIdStat, "Remote ID contacts", "0");
        SetStat(_activeStat, "Active now", "0");
        SetStat(_closestStat, "Closest contact", "—");
        SetStat(_videoStat, "Video candidates", "0");
        SetStat(_messageStat, "Remote ID messages", "0");
        SetStat(_bleStat, "BLE devices", "0");
        SetStat(_wifiStat, "Wi-Fi networks", "0");
        SetStat(_acousticStat, "Acoustic hint", "—");
    }

    private static Label Stat(string name)
    {
        return new Label
        {
            AutoSize = false,
            Width = 190,
            Height = 44,
            ForeColor = Color.White,
            BackColor = Color.FromArgb(12, 12, 12),
            Margin = new Padding(0, 0, 8, 8),
            Text = name
        };
    }

    private static void SetStat(Label? label, string name, string value)
    {
        if (label != null)
            label.Text = name + "\n" + value;
    }

    private string LocalAreaLine()
    {
        var clock = DateTimeOffset.Now.ToString("ddd h:mm tt");
        var zone = TimeZoneInfo.Local.DisplayName;
        var place = _localPlace.Length == 0 ? "Local area" : _localPlace;
        return $"LOCAL AREA\n{clock}   {zone}\n{place}   {_localWeather}\nEvents: {_localEvents}";
    }

    private async Task RefreshLocalArea()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "shadow-drone-detector/1.6 (local area)");
            var place = LocalAreaText.Place(await http.GetStringAsync("https://ipwho.is/"));
            if (place is not AreaPlace found)
            {
                SetLocal("Local area", "Weather unavailable", "No listed events for this area");
                return;
            }

            var weatherJson = http.GetStringAsync(LocalAreaText.ForecastUrl(found.Latitude, found.Longitude));
            var eventsJson = http.GetStringAsync(LocalAreaText.EventsUrl(found.Latitude, found.Longitude));
            string weather;
            string events;
            try
            {
                weather = LocalAreaText.Weather(await weatherJson);
            }
            catch (Exception)
            {
                weather = "Weather unavailable";
            }

            try
            {
                events = LocalAreaText.Events(await eventsJson);
            }
            catch (Exception)
            {
                events = "No listed events for this area";
            }

            SetLocal(found.Name, weather, events);
        }
        catch (Exception)
        {
            SetLocal("Local area", "Weather unavailable", "No listed events for this area");
        }
    }

    private void SetLocal(string place, string weather, string events)
    {
        if (IsDisposed)
            return;

        void Apply()
        {
            _localPlace = place;
            _localWeather = weather;
            _localEvents = events;
            if (_localArea != null)
                _localArea.Text = LocalAreaLine();
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(Apply);
            }
            catch (InvalidOperationException)
            {
            }
        }
        else
        {
            Apply();
        }
    }

    private void ExportPicture()
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "JSON (*.json)|*.json",
            FileName = "shadow-drone-export.json"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        var lines = _picture.Drones.Select(drone =>
            $"{drone.Kind}\t{drone.Name}\t{drone.ApId}\t{drone.RangeMeters}\t{drone.WingspanMeters:0.00} m\t{drone.Why}");
        File.WriteAllText(dialog.FileName, string.Join(Environment.NewLine, lines));
    }

    public void SetPicture(RadarPicture picture)
    {
        _picture = picture;
        var drones = picture.Drones;
        SetStat(_remoteIdStat, "Remote ID contacts", drones.Count.ToString());
        SetStat(_activeStat, "Active now", drones.Count(drone => drone.Pinned || picture.EchoDetected).ToString());
        var ranged = drones.Where(drone => drone.RangeMeters is double).OrderBy(drone => drone.RangeMeters).FirstOrDefault();
        SetStat(_closestStat, "Closest contact", ranged?.RangeMeters is double meters ? $"{meters:0} m" : "—");
        SetStat(_videoStat, "Video candidates", drones.Count(drone => drone.Why.Contains("video", StringComparison.OrdinalIgnoreCase)).ToString());
        SetStat(_messageStat, "Remote ID messages", drones.Count.ToString());
        SetStat(_bleStat, "BLE devices", "0");
        SetStat(_wifiStat, "Wi-Fi networks", (drones.Count + picture.HiddenWifi).ToString());
        SetStat(
            _acousticStat,
            "Acoustic hint",
            picture.EchoDetected
                ? $"{picture.EchoRangeMeters:0} m"
                : "ping");
        if (_airspace != null)
        {
            _airspace.BeginUpdate();
            _airspace.Items.Clear();
            foreach (var drone in drones)
            {
                var word = drone.Why.Contains("wifi", StringComparison.OrdinalIgnoreCase)
                    || drone.Why.Contains("access point", StringComparison.OrdinalIgnoreCase)
                    ? "possible drone"
                    : DroneRadar.PictureWord(drone.Kind);
                var range = drone.RangeMeters is double span ? $"{span:0} m" : "range open";
                var size = $"{drone.WingspanMeters:0.00} m";
                _airspace.Items.Add($"{word}  {drone.Name}  {range}  {size}");
            }

            if (_airspace.Items.Count == 0)
                _airspace.Items.Add("No detection yet.");
            _airspace.EndUpdate();
        }

        if (_feedList != null)
        {
            var line = drones.Count == 0
                ? $"{DateTime.Now:HH:mm:ss}  ping {(picture.EchoDetected ? "echo" : "quiet")}"
                : $"{DateTime.Now:HH:mm:ss}  {drones.Count} contact{(drones.Count == 1 ? "" : "s")}";
            _feedList.Items.Insert(0, line);
            while (_feedList.Items.Count > 40)
                _feedList.Items.RemoveAt(_feedList.Items.Count - 1);
        }

        _feeds?.Show(picture);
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
        PaintRadar(e.Graphics, new Size(RadarWidth, ClientSize.Height));
    }

    internal void PaintRadar(Graphics canvas, Size view)
    {
        _paintSize = view;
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
        int radarWidth = view.Width;
        float scale = 220f;
        float ox = radarWidth * 0.34f;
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

        canvas.DrawRectangle(boxPen, 16, 12, radarWidth - 32, 640);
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
            canvas.DrawString(_route, font, brush, 24, _paintSize.Height - 24);
    }

    private void DrawBars(Graphics canvas, Font font, Brush dim)
    {
        using var track = new SolidBrush(Color.FromArgb(40, 184, 184, 184));
        using var fill = new SolidBrush(Color.FromArgb(225, 6, 0));
        using var knob = new SolidBrush(Color.FromArgb(242, 242, 242));
        using var label = new SolidBrush(Color.FromArgb(255, 255, 255));
        double seconds = AcousticSensor.PingInterval(_pingSpeed).TotalSeconds;
        DrawOneBar(canvas, font, dim, label, track, fill, knob, "SPEED", $"{seconds:0.0} s", _pingSpeed, _paintSize.Height - 96, ref _speedBar);
        DrawOneBar(canvas, font, dim, label, track, fill, knob, "ECHO SENSITIVITY", $"{_echoSensitivity * 100:0}%", _echoSensitivity, _paintSize.Height - 58, ref _senseBar);
        canvas.DrawString("Mic gain stays on the jack.", font, dim, 470, _paintSize.Height - 78);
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
        float cardX = _paintSize.Width - 372f;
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

    private sealed class RadarCanvas : Panel
    {
        private readonly RadarForm _owner;

        public RadarCanvas(RadarForm owner)
        {
            _owner = owner;
            Dock = DockStyle.Fill;
            BackColor = Color.Black;
            DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            _owner.PaintRadar(e.Graphics, ClientSize);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            _owner.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _owner.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _owner.OnMouseUp(e);
        }
    }

    /// <summary>
    /// The PC camera and the PC radio, side by side. The picture stays on this machine.
    /// </summary>
    private sealed class CameraAndRadio : SplitContainer
    {
        private readonly Panel _preview;
        private readonly Label _cameraStatus;
        private readonly ListBox _radio;
        private IntPtr _capture;

        public CameraAndRadio()
        {
            Dock = DockStyle.Fill;
            Orientation = Orientation.Vertical;
            SplitterWidth = 8;
            BackColor = Color.FromArgb(184, 184, 184);
            Panel1.BackColor = Color.Black;
            Panel2.BackColor = Color.Black;

            var camera = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black };
            var cameraTitle = new Label
            {
                Text = "CAMERA FEED",
                Dock = DockStyle.Top,
                Height = 28,
                ForeColor = Color.FromArgb(225, 6, 0),
                BackColor = Color.Black,
                Font = new Font("Segoe UI", 12f, FontStyle.Bold)
            };
            var open = new Button
            {
                Text = "Open camera",
                Dock = DockStyle.Top,
                Height = 32,
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.White,
                BackColor = Color.FromArgb(20, 20, 20)
            };
            open.Click += (_, _) => OpenCamera();
            _cameraStatus = new Label
            {
                Text = "PC camera is off. The picture is not saved.",
                Dock = DockStyle.Top,
                Height = 24,
                ForeColor = Color.FromArgb(184, 184, 184),
                BackColor = Color.Black
            };
            _preview = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black };
            camera.Controls.Add(_preview);
            camera.Controls.Add(_cameraStatus);
            camera.Controls.Add(open);
            camera.Controls.Add(cameraTitle);

            var radio = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black };
            var radioTitle = new Label
            {
                Text = "RADIO FEED",
                Dock = DockStyle.Top,
                Height = 28,
                ForeColor = Color.FromArgb(225, 6, 0),
                BackColor = Color.Black,
                Font = new Font("Segoe UI", 12f, FontStyle.Bold)
            };
            _radio = new ListBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.Black,
                ForeColor = Color.White,
                BorderStyle = BorderStyle.None,
                Font = new Font("Segoe UI", 11f)
            };
            _radio.Items.Add("PC radio is quiet.");
            radio.Controls.Add(_radio);
            radio.Controls.Add(radioTitle);

            Panel1.Controls.Add(camera);
            Panel2.Controls.Add(radio);
            SplitterMoved += (_, _) => PlaceCamera();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (Width > SplitterWidth)
                SplitterDistance = Math.Max(160, Width / 2);
        }

        public void Show(RadarPicture picture)
        {
            _radio.BeginUpdate();
            _radio.Items.Clear();
            var echo = picture.EchoDetected
                ? $"echo {picture.EchoRangeMeters:0} m"
                : "echo quiet";
            _radio.Items.Add(echo);
            if (picture.Drones.Count == 0)
                _radio.Items.Add("No radio hit yet.");
            foreach (var drone in picture.Drones)
            {
                var word = drone.Why.Contains("wifi", StringComparison.OrdinalIgnoreCase)
                    || drone.Why.Contains("access point", StringComparison.OrdinalIgnoreCase)
                    ? "possible drone"
                    : DroneRadar.PictureWord(drone.Kind);
                var range = drone.RangeMeters is double meters ? $"{meters:0} m" : "range open";
                _radio.Items.Add($"{word}   {drone.Signal} dBm   {range}   {drone.Name}");
            }

            _radio.EndUpdate();
        }

        private void OpenCamera()
        {
            if (_capture != IntPtr.Zero)
                return;

            _capture = capCreateCaptureWindow(
                "shadow-camera",
                WS_CHILD | WS_VISIBLE,
                0,
                0,
                Math.Max(_preview.Width, 320),
                Math.Max(_preview.Height, 240),
                _preview.Handle,
                0);
            if (_capture == IntPtr.Zero || SendMessage(_capture, WM_CAP_DRIVER_CONNECT, 0, 0) == IntPtr.Zero)
            {
                CloseCamera();
                _cameraStatus.Text = "No camera on this PC.";
                return;
            }

            SendMessage(_capture, WM_CAP_SET_PREVIEWRATE, 33, 0);
            SendMessage(_capture, WM_CAP_SET_PREVIEW, 1, 0);
            _cameraStatus.Text = "Live PC camera. The picture stays here and is not saved.";
        }

        protected override void OnResize(EventArgs eventArgs)
        {
            base.OnResize(eventArgs);
            PlaceCamera();
        }

        private void PlaceCamera()
        {
            if (_capture != IntPtr.Zero)
                MoveWindow(_capture, 0, 0, Math.Max(_preview.Width, 1), Math.Max(_preview.Height, 1), true);
        }

        protected override void Dispose(bool disposing)
        {
            CloseCamera();
            base.Dispose(disposing);
        }

        private void CloseCamera()
        {
            if (_capture == IntPtr.Zero)
                return;

            SendMessage(_capture, WM_CAP_DRIVER_DISCONNECT, 0, 0);
            DestroyWindow(_capture);
            _capture = IntPtr.Zero;
        }

        private const int WS_CHILD = 0x40000000;
        private const int WS_VISIBLE = 0x10000000;
        private const int WM_CAP_START = 0x400;
        private const int WM_CAP_DRIVER_CONNECT = WM_CAP_START + 10;
        private const int WM_CAP_DRIVER_DISCONNECT = WM_CAP_START + 11;
        private const int WM_CAP_SET_PREVIEW = WM_CAP_START + 50;
        private const int WM_CAP_SET_PREVIEWRATE = WM_CAP_START + 52;

        [System.Runtime.InteropServices.DllImport("avicap32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr capCreateCaptureWindow(
            string title, int style, int x, int y, int width, int height, IntPtr parent, int id);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr window, int message, int wparam, int lparam);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool MoveWindow(IntPtr window, int x, int y, int width, int height, bool repaint);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr window);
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

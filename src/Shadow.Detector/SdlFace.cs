#if !WINDOWS
using System.Runtime.InteropServices;
using Shadow.Acoustic;

namespace Shadow.Detector;

/// <summary>
/// On-screen radar for Linux handhelds. Knulli has no Windows window, so the feed is drawn with SDL2.
/// </summary>
static class SdlFace
{
    const uint InitVideo = 0x00000020;
    const uint WindowFullscreen = 0x00001001;
    const uint QuitEvent = 0x100;
    const int Escape = 27;

    public static int Run(Func<CancellationToken, Task> session)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancel.Cancel();
        };

        if (Environment.GetEnvironmentVariable("SHADOW_SIM") != "1" && FbScreen.Run(session, cancel))
            return 0;

        if (!Open(out var window, out var renderer))
        {
            Console.Error.WriteLine("No SDL display. The probe is still running in the log.");
            try
            {
                session(cancel.Token).GetAwaiter().GetResult();
                return 0;
            }
            catch (OperationCanceledException)
            {
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        if (Environment.GetEnvironmentVariable("SHADOW_SIM") == "1")
            StartSim(cancel.Token);
        else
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
                    LiveBoard.Fail(ex.Message);
                    Console.Error.WriteLine(ex.Message);
                }
            });
        }

        var frame = new byte[56];
        var quit = false;
        while (!quit && !cancel.IsCancellationRequested)
        {
            while (SDL_PollEvent(frame) != 0)
            {
                var kind = BitConverter.ToUInt32(frame, 0);
                if (kind == QuitEvent)
                    quit = true;
                if (kind == 0x300 && frame.Length >= 24 && BitConverter.ToInt32(frame, 20) == Escape)
                    quit = true;
            }

            Draw(renderer);
            SDL_RenderPresent(renderer);
            SDL_Delay(33);
        }

        cancel.Cancel();
        SDL_DestroyRenderer(renderer);
        SDL_DestroyWindow(window);
        SDL_Quit();
        return 0;
    }

    static void StartSim(CancellationToken cancel)
    {
        _ = Task.Run(async () =>
        {
            var step = 0;
            while (!cancel.IsCancellationRequested)
            {
                var range = 50 + 70 * (0.5 + 0.5 * Math.Sin(step / 8.0));
                LiveBoard.Post(new RadarPicture
                {
                    Drones =
                    [
                        new DroneModel
                        {
                            Name = "DJI-Mavic-42",
                            ApId = "DJI-Mavic-42  60:60:1F:11:22:33",
                            SizeClass = "large",
                            WingspanMeters = 0.9,
                            Rotors = 4,
                            RangeMeters = range,
                            Why = "wifi access point",
                            Signal = -58,
                            Pinned = true
                        }
                    ],
                    HiddenWifi = 1,
                    HiddenPortals = 0,
                    EchoDetected = true,
                    EchoRangeMeters = range
                }, $"SONAR {range:0} M");
                step++;
                await Task.Delay(500, cancel);
            }
        }, cancel);
    }

    static bool Open(out IntPtr window, out IntPtr renderer)
    {
        window = IntPtr.Zero;
        renderer = IntPtr.Zero;
        var saved = Environment.GetEnvironmentVariable("SDL_VIDEODRIVER");
        foreach (var driver in new[] { saved, "kmsdrm", "wayland", "x11", "" })
        {
            if (driver == null)
                continue;
            if (driver.Length == 0)
                Environment.SetEnvironmentVariable("SDL_VIDEODRIVER", null);
            else
                Environment.SetEnvironmentVariable("SDL_VIDEODRIVER", driver);

            if (SDL_Init(InitVideo) != 0)
            {
                Console.Error.WriteLine($"SDL_Init {driver}: {SDL_GetError()}");
                continue;
            }

            // RG35XX+ panel is 640x480. A 0x0 fullscreen window is rejected by kmsdrm.
            window = SDL_CreateWindow("Shadow Drone Detector", 0x2FFF0000, 0x2FFF0000, 640, 480, 0);
            if (window == IntPtr.Zero)
            {
                Console.Error.WriteLine($"Window failed on {driver}: {SDL_GetError()}");
                SDL_Quit();
                continue;
            }

            SDL_SetWindowFullscreen(window, WindowFullscreen);

            renderer = SDL_CreateRenderer(window, -1, 2);
            if (renderer == IntPtr.Zero)
                renderer = SDL_CreateRenderer(window, -1, 1);
            if (renderer == IntPtr.Zero)
            {
                SDL_DestroyWindow(window);
                SDL_Quit();
                continue;
            }

            Console.Error.WriteLine($"Display: {driver}");
            return true;
        }

        Console.Error.WriteLine("SDL_Init failed: " + SDL_GetError());
        return false;
    }

    static IntPtr _texture;

    static void Draw(IntPtr renderer)
    {
        var pixels = PanelImage.Render();
        if (_texture == IntPtr.Zero)
            _texture = SDL_CreateTexture(renderer, 0x16362004, 1, PanelImage.Width, PanelImage.Height);
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            SDL_UpdateTexture(_texture, IntPtr.Zero, pin.AddrOfPinnedObject(), PanelImage.Width * 4);
        }
        finally
        {
            pin.Free();
        }

        SDL_GetRendererOutputSize(renderer, out var width, out var height);
        if (width < 64 || height < 64)
        {
            width = PanelImage.Width;
            height = PanelImage.Height;
        }

        var dest = new SdlRect { X = 0, Y = 0, W = width, H = height };
        SDL_RenderCopy(renderer, _texture, IntPtr.Zero, ref dest);
    }

    static void DrawBox(IntPtr renderer, int width, int height, RadarPicture picture)
    {
        float scale = Math.Min(width, height) * 0.42f;
        float ox = width * 0.48f;
        float oy = height * 0.58f;
        double turn = (Environment.TickCount64 % 16000) / 16000.0 * Math.PI * 2;
        float cos = (float)Math.Cos(turn);
        float sin = (float)Math.Sin(turn);

        (float X, float Y) Project(float x, float y, float z)
        {
            float dx = x - 0.5f;
            float dy = y - 0.5f;
            float xr = 0.5f + dx * cos - dy * sin;
            float yr = 0.5f + dx * sin + dy * cos;
            return (ox + (xr - yr) * 0.8660254f * scale, oy + (xr + yr) * 0.5f * scale - z * scale);
        }

        void Line(float x1, float y1, float z1, float x2, float y2, float z2, byte r, byte g, byte b)
        {
            var a = Project(x1, y1, z1);
            var c = Project(x2, y2, z2);
            SDL_SetRenderDrawColor(renderer, r, g, b, 255);
            SDL_RenderDrawLine(renderer, (int)a.X, (int)a.Y, (int)c.X, (int)c.Y);
        }

        for (var n = 0; n <= 11; n++)
        {
            float t = n / 11f;
            Line(t, 0, 0, t, 1, 0, 90, 90, 90);
            Line(0, t, 0, 1, t, 0, 90, 90, 90);
        }

        Line(0, 0, 0, 1, 0, 0, 184, 184, 184);
        Line(1, 0, 0, 1, 1, 0, 184, 184, 184);
        Line(1, 1, 0, 0, 1, 0, 184, 184, 184);
        Line(0, 1, 0, 0, 0, 0, 184, 184, 184);
        Line(0, 0, 1, 1, 0, 1, 184, 184, 184);
        Line(1, 0, 1, 1, 1, 1, 184, 184, 184);
        Line(1, 1, 1, 0, 1, 1, 184, 184, 184);
        Line(0, 1, 1, 0, 0, 1, 184, 184, 184);
        Line(0, 0, 0, 0, 0, 1, 184, 184, 184);
        Line(1, 0, 0, 1, 0, 1, 184, 184, 184);
        Line(1, 1, 0, 1, 1, 1, 184, 184, 184);
        Line(0, 1, 0, 0, 1, 1, 184, 184, 184);

        if (picture.EchoDetected && picture.EchoRangeMeters is double range)
        {
            float radius = Math.Min(0.47f, (float)(range / 257.25) * 0.5f);
            (float X, float Y)? previous = null;
            for (var step = 0; step <= 48; step++)
            {
                double angle = step / 48.0 * Math.PI * 2;
                var point = Project(0.5f + radius * (float)Math.Sin(angle), 0.5f - radius * (float)Math.Cos(angle), 0.02f);
                if (previous is { } from)
                {
                    SDL_SetRenderDrawColor(renderer, 225, 6, 0, 255);
                    SDL_RenderDrawLine(renderer, (int)from.X, (int)from.Y, (int)point.X, (int)point.Y);
                }

                previous = point;
            }
        }

        Text(renderer, 16, 16, "5D BOX", 2, 242, 242, 242);
        Text(renderer, 16, 40, LiveBoard.Sonar, 2, 225, 6, 0);
    }

    static void DrawFeed(IntPtr renderer, int left, int width, int height, RadarPicture picture)
    {
        SDL_SetRenderDrawColor(renderer, 40, 40, 40, 255);
        SDL_RenderDrawLine(renderer, left, 0, left, height);
        Text(renderer, left + 16, 16, "CAMERA", 2, 225, 6, 0);
        var camera = File.Exists("/dev/video0") ? "camera ready" : "no camera";
        Text(renderer, left + 16, 42, camera, 2, 184, 184, 184);
        Text(renderer, left + 16, 80, "RADIO", 2, 225, 6, 0);
        var y = 106;
        if (!string.IsNullOrEmpty(LiveBoard.Error))
        {
            Text(renderer, left + 16, y, Trim(LiveBoard.Error, 22), 1, 225, 6, 0);
            y += 16;
        }

        if (picture.Drones.Count == 0)
        {
            Text(renderer, left + 16, y, "no radio hit", 2, 242, 242, 242);
            return;
        }

        foreach (var drone in picture.Drones.Take(8))
        {
            var word = drone.Why.Contains("wifi", StringComparison.OrdinalIgnoreCase)
                ? "possible drone"
                : DroneRadar.PictureWord(drone.Kind);
            var range = drone.RangeMeters is double meters ? $"{meters:0}m" : "";
            Text(renderer, left + 16, y, Trim($"{word} {range}", 24), 1, 242, 242, 242);
            y += 16;
            if (y > height - 20)
                break;
        }
    }

    static string Trim(string text, int length)
    {
        var upper = text.ToUpperInvariant();
        return upper.Length <= length ? upper : upper[..length];
    }

    static void Text(IntPtr renderer, int x, int y, string text, int scale, byte r, byte g, byte b)
    {
        SDL_SetRenderDrawColor(renderer, r, g, b, 255);
        var cursor = x;
        foreach (var ch in text.ToUpperInvariant())
        {
            if (!Glyphs.TryGetValue(ch, out var rows))
            {
                cursor += 6 * scale;
                continue;
            }

            for (var row = 0; row < 7; row++)
            {
                var bits = rows[row];
                for (var col = 0; col < 5; col++)
                {
                    if ((bits & (1 << (4 - col))) == 0)
                        continue;
                    var rect = new SdlRect
                    {
                        X = cursor + col * scale,
                        Y = y + row * scale,
                        W = scale,
                        H = scale
                    };
                    SDL_RenderFillRect(renderer, ref rect);
                }
            }

            cursor += 6 * scale;
        }
    }

    internal static readonly Dictionary<char, byte[]> Glyphs = BuildGlyphs();

    static Dictionary<char, byte[]> BuildGlyphs()
    {
        var map = new Dictionary<char, byte[]>();
        void Add(char ch, string rows) => map[ch] = rows.Split(' ').Select(row => Convert.ToByte(row, 2)).ToArray();
        Add('A', "01110 10001 10001 11111 10001 10001 10001");
        Add('B', "11110 10001 10001 11110 10001 10001 11110");
        Add('C', "01110 10001 10000 10000 10000 10001 01110");
        Add('D', "11110 10001 10001 10001 10001 10001 11110");
        Add('E', "11111 10000 10000 11110 10000 10000 11111");
        Add('F', "11111 10000 10000 11110 10000 10000 10000");
        Add('G', "01110 10001 10000 10111 10001 10001 01110");
        Add('H', "10001 10001 10001 11111 10001 10001 10001");
        Add('I', "01110 00100 00100 00100 00100 00100 01110");
        Add('J', "00111 00010 00010 00010 10010 10010 01100");
        Add('K', "10001 10010 10100 11000 10100 10010 10001");
        Add('L', "10000 10000 10000 10000 10000 10000 11111");
        Add('M', "10001 11011 10101 10101 10001 10001 10001");
        Add('N', "10001 11001 10101 10011 10001 10001 10001");
        Add('O', "01110 10001 10001 10001 10001 10001 01110");
        Add('P', "11110 10001 10001 11110 10000 10000 10000");
        Add('Q', "01110 10001 10001 10001 10101 10010 01101");
        Add('R', "11110 10001 10001 11110 10100 10010 10001");
        Add('S', "01111 10000 10000 01110 00001 00001 11110");
        Add('T', "11111 00100 00100 00100 00100 00100 00100");
        Add('U', "10001 10001 10001 10001 10001 10001 01110");
        Add('V', "10001 10001 10001 10001 10001 01010 00100");
        Add('W', "10001 10001 10001 10101 10101 10101 01010");
        Add('X', "10001 10001 01010 00100 01010 10001 10001");
        Add('Y', "10001 10001 01010 00100 00100 00100 00100");
        Add('Z', "11111 00001 00010 00100 01000 10000 11111");
        Add('0', "01110 10001 10011 10101 11001 10001 01110");
        Add('1', "00100 01100 00100 00100 00100 00100 01110");
        Add('2', "01110 10001 00001 00010 00100 01000 11111");
        Add('3', "11110 00001 00001 01110 00001 00001 11110");
        Add('4', "00010 00110 01010 10010 11111 00010 00010");
        Add('5', "11111 10000 10000 11110 00001 00001 11110");
        Add('6', "01110 10000 10000 11110 10001 10001 01110");
        Add('7', "11111 00001 00010 00100 01000 01000 01000");
        Add('8', "01110 10001 10001 01110 10001 10001 01110");
        Add('9', "01110 10001 10001 01111 00001 00001 01110");
        Add(' ', "00000 00000 00000 00000 00000 00000 00000");
        Add('.', "00000 00000 00000 00000 00000 01100 01100");
        Add('-', "00000 00000 00000 11111 00000 00000 00000");
        Add(':', "00000 01100 01100 00000 01100 01100 00000");
        return map;
    }

    struct SdlRect
    {
        public int X;
        public int Y;
        public int W;
        public int H;
    }

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_Init")]
    static extern int SDL_Init(uint flags);

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_Quit")]
    static extern void SDL_Quit();

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_CreateWindow", CharSet = CharSet.Ansi)]
    static extern IntPtr SDL_CreateWindow(string title, int x, int y, int w, int h, uint flags);

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_DestroyWindow")]
    static extern void SDL_DestroyWindow(IntPtr window);

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_SetWindowFullscreen")]
    static extern int SDL_SetWindowFullscreen(IntPtr window, uint flags);

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_CreateRenderer")]
    static extern IntPtr SDL_CreateRenderer(IntPtr window, int index, uint flags);

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_DestroyRenderer")]
    static extern void SDL_DestroyRenderer(IntPtr renderer);

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_SetRenderDrawColor")]
    static extern int SDL_SetRenderDrawColor(IntPtr renderer, byte r, byte g, byte b, byte a);

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_RenderClear")]
    static extern int SDL_RenderClear(IntPtr renderer);

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_RenderDrawLine")]
    static extern int SDL_RenderDrawLine(IntPtr renderer, int x1, int y1, int x2, int y2);

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_RenderFillRect")]
    static extern int SDL_RenderFillRect(IntPtr renderer, ref SdlRect rect);

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_RenderPresent")]
    static extern void SDL_RenderPresent(IntPtr renderer);

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_CreateTexture")]
    static extern IntPtr SDL_CreateTexture(IntPtr renderer, uint format, int access, int w, int h);

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_UpdateTexture")]
    static extern int SDL_UpdateTexture(IntPtr texture, IntPtr rect, IntPtr pixels, int pitch);

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_RenderCopy")]
    static extern int SDL_RenderCopy(IntPtr renderer, IntPtr texture, IntPtr src, ref SdlRect dest);

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_PollEvent")]
    static extern int SDL_PollEvent(byte[] @event);

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_Delay")]
    static extern void SDL_Delay(uint ms);

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_GetRendererOutputSize")]
    static extern int SDL_GetRendererOutputSize(IntPtr renderer, out int w, out int h);

    static string SDL_GetError()
    {
        var pointer = SDL_GetErrorPtr();
        return pointer == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(pointer) ?? "";
    }

    [DllImport("libSDL2-2.0.so.0", EntryPoint = "SDL_GetError")]
    static extern IntPtr SDL_GetErrorPtr();
}
#endif

#if !WINDOWS
using System.Runtime.InteropServices;

namespace Shadow.Detector;

/// <summary>
/// Paints the RG35XX+ panel through /dev/fb0 when SDL cannot take the Anbernic display.
/// </summary>
static class FbScreen
{
    const int FbGetVar = 0x4600;
    const int FbGetFix = 0x4602;
    const int FbPan = 0x4606;

    public static bool Run(Func<CancellationToken, Task> session, CancellationTokenSource cancel)
    {
        if (!File.Exists("/dev/fb0"))
            return false;

        int fd;
        try
        {
            fd = open("/dev/fb0", 2);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Framebuffer: " + ex.Message);
            return false;
        }

        if (fd < 0)
        {
            Console.Error.WriteLine("Framebuffer open failed, errno " + Marshal.GetLastWin32Error());
            return false;
        }

        var info = new byte[256];
        if (ioctl(fd, FbGetVar, info) != 0)
        {
            close(fd);
            Console.Error.WriteLine("Framebuffer var read failed, errno " + Marshal.GetLastWin32Error());
            return false;
        }

        var xres = BitConverter.ToUInt32(info, 0);
        var yres = BitConverter.ToUInt32(info, 4);
        var xvirt = BitConverter.ToUInt32(info, 8);
        var yvirt = BitConverter.ToUInt32(info, 12);
        var yoffset = BitConverter.ToUInt32(info, 20);
        var bpp = BitConverter.ToUInt32(info, 24);
        if (xres < 64 || yres < 64 || (bpp != 16 && bpp != 32))
        {
            close(fd);
            Console.Error.WriteLine($"Framebuffer {xres}x{yres} {bpp}bpp is not the RG35XX+ panel.");
            return false;
        }

        if (yvirt < yres)
            yvirt = yres;

        // The H700 panel is 640x480 with a 640x960 buffer. EmulationStation
        // often leaves the visible page on the second half, so the first
        // page stays off-screen. Show page 0 and also paint the old page.
        BitConverter.GetBytes(0u).CopyTo(info, 16);
        BitConverter.GetBytes(0u).CopyTo(info, 20);
        BitConverter.GetBytes(0u).CopyTo(info, 84);
        if (ioctl(fd, FbPan, info) != 0)
            Console.Error.WriteLine("Framebuffer pan failed, errno " + Marshal.GetLastWin32Error());

        var pitch = (int)(Math.Max(xvirt, xres) * (bpp / 8));
        var fix = new byte[256];
        if (ioctl(fd, FbGetFix, fix) == 0)
        {
            var line = BitConverter.ToUInt32(fix, 48);
            if (line >= xres * (bpp / 8) && line <= 16384)
                pitch = (int)line;
        }

        var pages = (int)yvirt;
        var mapLength = pitch * pages;
        var map = mmap(IntPtr.Zero, (nuint)mapLength, 3, 1, fd, 0);
        if (map == new IntPtr(-1) || map == IntPtr.Zero)
        {
            close(fd);
            Console.Error.WriteLine("Could not map /dev/fb0.");
            return false;
        }

        Console.Error.WriteLine($"Panel: /dev/fb0 {xres}x{yres} virtual {xvirt}x{yvirt} offset {yoffset} pitch {pitch} {bpp}bpp");
        Start(session, cancel.Token);
        while (!cancel.IsCancellationRequested)
        {
            Blit(map, pitch, (int)xres, (int)bpp, 0);
            if (pages >= PanelImage.Height * 2)
                Blit(map, pitch, (int)xres, (int)bpp, PanelImage.Height);
            Thread.Sleep(33);
        }

        munmap(map, (nuint)mapLength);
        close(fd);
        return true;
    }

    static void Start(Func<CancellationToken, Task> session, CancellationToken cancel)
    {
        if (Environment.GetEnvironmentVariable("SHADOW_SIM") == "1")
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                await session(cancel);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                LiveBoard.Fail(ex.Message);
                Console.Error.WriteLine(ex.Message);
            }
        }, cancel);
    }

    static void Blit(IntPtr map, int pitch, int width, int bpp, int top)
    {
        var src = PanelImage.Render();
        var rowBytes = Math.Min(width, PanelImage.Width);
        var rows = PanelImage.Height;
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < rowBytes; x++)
            {
                var s = (y * PanelImage.Width + x) * 4;
                var d = (top + y) * pitch + x * (bpp / 8);
                if (bpp == 32)
                {
                    Marshal.WriteByte(map, d, src[s]);
                    Marshal.WriteByte(map, d + 1, src[s + 1]);
                    Marshal.WriteByte(map, d + 2, src[s + 2]);
                    Marshal.WriteByte(map, d + 3, src[s + 3]);
                }
                else
                {
                    var r = src[s + 2];
                    var g = src[s + 1];
                    var b = src[s];
                    var rgb = (ushort)(((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3));
                    Marshal.WriteInt16(map, d, (short)rgb);
                }
            }
        }
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    static extern int open(string path, int flags);

    [DllImport("libc", EntryPoint = "close")]
    static extern int close(int fd);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    static extern int ioctl(int fd, int request, byte[] data);

    [DllImport("libc", EntryPoint = "mmap", SetLastError = true)]
    static extern IntPtr mmap(IntPtr addr, nuint length, int prot, int flags, int fd, nint offset);

    [DllImport("libc", EntryPoint = "munmap")]
    static extern int munmap(IntPtr addr, nuint length);
}
#endif

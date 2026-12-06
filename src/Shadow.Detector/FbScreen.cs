#if !WINDOWS
using System.Runtime.InteropServices;

namespace Shadow.Detector;

/// <summary>
/// Paints the RG35XX+ panel through /dev/fb0 when SDL cannot take the Anbernic display.
/// </summary>
static class FbScreen
{
    const int FbGetVar = 0x4600;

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
            return false;

        var info = new byte[160];
        if (ioctl(fd, FbGetVar, info) != 0)
        {
            close(fd);
            return false;
        }

        var xres = BitConverter.ToUInt32(info, 0);
        var yres = BitConverter.ToUInt32(info, 4);
        var xvirt = BitConverter.ToUInt32(info, 8);
        var bpp = BitConverter.ToUInt32(info, 24);
        if (xres < 64 || yres < 64 || (bpp != 16 && bpp != 32))
        {
            close(fd);
            Console.Error.WriteLine($"Framebuffer {xres}x{yres} {bpp}bpp is not the RG35XX+ panel.");
            return false;
        }

        var pitch = (int)(Math.Max(xvirt, xres) * (bpp / 8));
        var mapLength = pitch * (int)yres;
        var map = mmap(IntPtr.Zero, (nuint)mapLength, 3, 1, fd, 0);
        if (map == new IntPtr(-1) || map == IntPtr.Zero)
        {
            close(fd);
            Console.Error.WriteLine("Could not map /dev/fb0.");
            return false;
        }

        Console.Error.WriteLine($"Panel: /dev/fb0 {xres}x{yres} {bpp}bpp");
        Start(session, cancel.Token);
        while (!cancel.IsCancellationRequested)
        {
            Blit(map, pitch, (int)xres, (int)yres, (int)bpp);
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

    static void Blit(IntPtr map, int pitch, int width, int height, int bpp)
    {
        var src = PanelImage.Render();
        var rowBytes = Math.Min(width, PanelImage.Width);
        var rows = Math.Min(height, PanelImage.Height);
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < rowBytes; x++)
            {
                var s = (y * PanelImage.Width + x) * 4;
                var d = y * pitch + x * (bpp / 8);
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

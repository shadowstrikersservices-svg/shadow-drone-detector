using System.Diagnostics;
using System.Runtime.InteropServices;
using Shadow.Acoustic;

namespace Shadow.Pulse;

public static class LinuxAudio
{
    public static IAcousticDuplex Open()
    {
        PrepareRuntime();
        if (AlsaDuplex.PreferUsbCapture())
            return new AlsaDuplex();

        if (TryPulse())
            return new PulseDuplex();

        StartPulse();
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline)
        {
            if (TryPulse())
                return new PulseDuplex();
            Thread.Sleep(200);
        }

        if (AlsaDuplex.Available())
            return new AlsaDuplex();

        throw new InvalidOperationException("Could not open audio. Linux needs PulseAudio, PipeWire, or ALSA.");
    }

    private static void PrepareRuntime()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")))
            return;

        var dir = Path.Combine(Path.GetTempPath(), "shadow-runtime-" + geteuid());
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", dir);
    }

    private static bool TryPulse()
    {
        try
        {
            return PulseDuplex.Available();
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void StartPulse()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "pulseaudio",
                Arguments = "--start",
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            });
            process?.WaitForExit(4000);
        }
        catch (Exception)
        {
        }
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint geteuid();
}

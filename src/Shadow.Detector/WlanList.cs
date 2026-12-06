#if WINDOWS
using System.Diagnostics;
using Shadow.Acoustic;

namespace Shadow.Detector;

public static class WlanList
{
    public static List<AccessPoint> Read()
    {
        try
        {
            var start = new ProcessStartInfo("netsh", "wlan show networks mode=bssid")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(start);
            if (process == null)
                return [];

            var text = process.StandardOutput.ReadToEnd();
            process.WaitForExit(2500);
            return NetshNetworks.Parse(text);
        }
        catch (Exception)
        {
            return [];
        }
    }

}

#endif

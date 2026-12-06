using Android.Content;
using Android.Net.Wifi;

namespace Shadow.Detector.Android;

public static class ApScan
{
    public static List<Shadow.Acoustic.AccessPoint> Read()
    {
        var found = new List<Shadow.Acoustic.AccessPoint>();
        try
        {
            var manager = (WifiManager?)global::Android.App.Application.Context.GetSystemService(Context.WifiService);
            if (manager == null)
                return found;

            manager.StartScan();
            var results = manager.ScanResults;
            if (results == null)
                return found;

            foreach (var result in results)
            {
                if (result == null)
                    continue;
                found.Add(new Shadow.Acoustic.AccessPoint(result.Ssid ?? "", result.Bssid ?? "", result.Level));
            }
        }
        catch (Exception)
        {
        }

        return found;
    }
}

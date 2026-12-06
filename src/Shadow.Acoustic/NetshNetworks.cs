using System.Text.RegularExpressions;

namespace Shadow.Acoustic;

public static class NetshNetworks
{
    private static readonly Regex Mac = new(@"([0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}", RegexOptions.Compiled);

    public static List<AccessPoint> Parse(string text)
    {
        var found = new List<AccessPoint>();
        var ssid = "";
        string? mac = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("SSID ", StringComparison.OrdinalIgnoreCase) && line.Contains(':') && !line.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase))
            {
                ssid = line[(line.IndexOf(':') + 1)..].Trim();
                mac = null;
                continue;
            }

            var macMatch = Mac.Match(line);
            if (line.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase) && macMatch.Success)
            {
                mac = macMatch.Value;
                continue;
            }

            if (mac != null && line.StartsWith("Signal", StringComparison.OrdinalIgnoreCase))
            {
                int strength = 0;
                var digits = new string(line.Where(char.IsDigit).ToArray());
                if (digits.Length > 0)
                    int.TryParse(digits, out strength);
                found.Add(new AccessPoint(ssid, mac, strength));
                mac = null;
            }
        }

        return found;
    }
}

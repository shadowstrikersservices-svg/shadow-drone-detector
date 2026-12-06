using System.Net.Http;
using System.Text;
using System.Text.Json;
using Shadow.Acoustic;

namespace Shadow.Detector;

/// <summary>
/// Posts the live 5D box to the one dashboard on this machine. A closed port is ignored.
/// </summary>
static class RadarLink
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMilliseconds(500) };
    static int busy;

    public static void Publish(RadarPicture picture, string? route, double? pingSpeed, double? echoSensitivity)
    {
        if (Interlocked.Exchange(ref busy, 1) == 1)
            return;

        var contacts = picture.Drones.Select(drone =>
        {
            var ap = (drone.ApId ?? "").Split("  ", 2, StringSplitOptions.None);
            var ssid = ap.Length > 0 && ap[0].Length > 0 ? ap[0] : drone.Name;
            var bssid = ap.Length > 1 ? ap[1] : "";
            return new
            {
                kind = drone.Kind,
                word = DroneRadar.PictureWord(drone.Kind),
                photo = DroneRadar.PhotoFile(drone.Kind),
                ssid,
                bssid,
                signal = drone.Signal,
                rangeMeters = drone.RangeMeters,
                domain = drone.Domain,
                pinned = drone.Pinned,
                why = drone.Why,
                cellColumn = drone.CellColumn,
                cellRow = drone.CellRow
            };
        }).ToArray();

        var payload = JsonSerializer.Serialize(new
        {
            echoDetected = picture.EchoDetected,
            echoRangeMeters = picture.EchoRangeMeters,
            route,
            pingSpeed,
            echoSensitivity,
            contacts
        });

        _ = Task.Run(async () =>
        {
            try
            {
                using var body = new StringContent(payload, Encoding.UTF8, "application/json");
                await Http.PostAsync("http://127.0.0.1:8765/api/radar", body);
            }
            catch (Exception)
            {
                // The dashboard is optional. The radar window still runs on its own.
            }
            finally
            {
                Interlocked.Exchange(ref busy, 0);
            }
        });
    }
}

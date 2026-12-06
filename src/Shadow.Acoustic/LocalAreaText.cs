using System.Globalization;
using System.Text.Json;

namespace Shadow.Acoustic;

public readonly record struct AreaPlace(string Name, double Latitude, double Longitude);

/// <summary>
/// Turns public local-area JSON into the time-adjacent lines the detector shows.
/// </summary>
public static class LocalAreaText
{
    public static AreaPlace? Place(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False)
            return null;
        if (!root.TryGetProperty("latitude", out var latitude) || !root.TryGetProperty("longitude", out var longitude))
            return null;
        if (!latitude.TryGetDouble(out var lat) || !longitude.TryGetDouble(out var lon))
            return null;

        var city = Text(root, "city");
        var region = Text(root, "region");
        var name = string.Join(", ", new[] { city, region }.Where(part => part.Length > 0));
        if (name.Length == 0)
            name = "Local area";
        return new AreaPlace(name, lat, lon);
    }

    public static string Weather(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("current", out var current))
            return "Weather unavailable";

        var temperature = current.TryGetProperty("temperature_2m", out var degrees) && degrees.TryGetDouble(out var value)
            ? $"{Math.Round(value).ToString(CultureInfo.InvariantCulture)}°F"
            : "—";
        var sky = current.TryGetProperty("weather_code", out var code) && code.TryGetInt32(out var number)
            ? Sky(number)
            : "weather";
        var wind = current.TryGetProperty("wind_speed_10m", out var speed) && speed.TryGetDouble(out var mph)
            ? $"wind {Math.Round(mph).ToString(CultureInfo.InvariantCulture)} mph"
            : "wind —";
        return $"{temperature}  {sky}  {wind}";
    }

    public static string Events(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("features", out var features) || features.ValueKind != JsonValueKind.Array)
            return "No listed events for this area";

        var names = new List<string>();
        foreach (var feature in features.EnumerateArray())
        {
            if (names.Count == 3)
                break;
            if (!feature.TryGetProperty("properties", out var properties))
                continue;
            var name = Text(properties, "event");
            if (name.Length == 0)
                name = Text(properties, "headline");
            if (name.Length > 0)
                names.Add(name);
        }

        return names.Count == 0 ? "No listed events for this area" : string.Join(" · ", names);
    }

    public static string ForecastUrl(double latitude, double longitude)
    {
        var lat = latitude.ToString(CultureInfo.InvariantCulture);
        var lon = longitude.ToString(CultureInfo.InvariantCulture);
        return $"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}&current=temperature_2m,weather_code,wind_speed_10m&temperature_unit=fahrenheit&wind_speed_unit=mph&timezone=auto";
    }

    public static string EventsUrl(double latitude, double longitude)
    {
        var lat = latitude.ToString(CultureInfo.InvariantCulture);
        var lon = longitude.ToString(CultureInfo.InvariantCulture);
        return $"https://api.weather.gov/alerts/active?point={lat},{lon}";
    }

    private static string Text(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            return "";
        return value.GetString()?.Trim() ?? "";
    }

    private static string Sky(int code) => code switch
    {
        0 => "clear",
        1 or 2 or 3 => "cloudy",
        45 or 48 => "fog",
        51 or 53 or 55 or 56 or 57 => "drizzle",
        61 or 63 or 65 or 80 or 81 or 82 => "rain",
        71 or 73 or 75 or 77 or 85 or 86 => "snow",
        95 or 96 or 99 => "thunder",
        _ => "weather"
    };
}

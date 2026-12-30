using System.Text.RegularExpressions;
using Microsoft.UI.Xaml.Media.Imaging;

namespace FloatingDesktop;

/// Matches the words on Windows' own weather button with Microsoft's drawings for them: the same files the taskbar shows.
static class Weather
{
    const string Source = "https://assets.msn.com/weathermapdata/1/static/weather/Icons/taskbar_v10/Condition_Card/";
    static readonly HttpClient web = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// From the button's name, like "Widgets 48°F Clear": on a small screen its texts are only "48°".
    public static (string Temperature, string Words)? Read(string name) =>
        Regex.Match(name, @"([-−]?\d+\s?°[CF]?)\s+(\S.*)$") is { Success: true } found ? (found.Groups[1].Value, found.Groups[2].Value.Trim()) : null;

    // ponytail: English words only; in other languages the picture falls back to the cloud. Add a table if someone needs it.
    public static string Picture(string words, bool night)
    {
        string text = words.ToLowerInvariant();
        bool Has(params string[] any) => any.Any(text.Contains);
        if (Has("thunder", "t-storm", "lightning")) return "ThunderstormsV2";
        if (Has("hail")) return night ? "HailNightV2" : "HailDayV2";
        if (Has("freezing rain", "freezing drizzle")) return "FreezingRainV2";
        if (Has("sleet", "ice pellets")) return "IcePelletsV2";
        if (Has("rain") && Has("snow")) return "RainSnowV2";
        if (Has("snow", "flurr", "blizzard"))
            return Has("shower") ? night ? "SnowShowersNightV2" : "SnowShowersDayV2" : Has("heavy", "blizzard") ? "HeavySnowV2" : "LightSnowV2";
        if (Has("rain", "shower"))
            return Has("shower") ? Has("light") ? night ? "LightRainShowerNight" : "LightRainShowerDay" : night ? "RainShowersNightV2" : "RainShowersDayV2"
                : Has("light") ? "LightRainV3" : "ModerateRainV2";
        if (Has("drizzle")) return "HeavyDrizzle";
        if (Has("fog", "mist")) return "FogV2";
        if (Has("haz", "smok", "dust", "sand")) return night ? "HazeSmokeNightV2_106" : "HazySmokeV2";
        if (Has("wind", "breez")) return "WindyV2";
        if (Has("mostly cloudy")) return night ? "MostlyCloudyNightV2" : "MostlyCloudyDayV2";
        if (Has("partly")) return night ? "PartlyCloudyNightV2" : Has("sunny") ? "D200PartlySunnyV2" : "PartlyCloudyDayV3";
        if (Has("mostly sunny", "mostly clear")) return night ? "MostlyClearNight" : "MostlySunnyDay";
        if (Has("sunny")) return "SunnyDayV3";
        if (Has("clear")) return night ? "ClearNightV3" : "SunnyDayV3";
        return "CloudyV3";
    }

    /// Kept on disk after the first time, so that it also shows without internet.
    public static async Task<SvgImageSource?> Load(string picture)
    {
        string file = Path.Combine(Program.Folder, "weather", picture + ".svg");
        try
        {
            if (!File.Exists(file))
            {
                var drawing = await web.GetByteArrayAsync(Source + picture + ".svg");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllBytesAsync(file, drawing);
            }
        }
        catch (Exception problem) when (problem is HttpRequestException or TaskCanceledException or IOException) { return null; }
        return new SvgImageSource(new Uri(file));
    }
}

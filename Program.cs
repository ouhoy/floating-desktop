using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace FloatingDesktop;

static class Program
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FloatingDesktop");

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--check"]) return Check();
        if (args is ["--guard", var id]) return Guard(int.Parse(id));

        using var only = new Mutex(true, "FloatingDesktop", out bool first);
        if (!first) return 0;
        Process.Start(Environment.ProcessPath!, $"--guard {Environment.ProcessId}");
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(_ =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                new App();
            });
        }
        finally { Taskbar.Show(); }
        return 0;
    }

    /// A second copy that waits for the app to end, even by a crash, and then makes the normal taskbar visible again.
    static int Guard(int id)
    {
        try { Process.GetProcessById(id).WaitForExit(); }
        catch (ArgumentException) { } // already gone
        Taskbar.Show();
        return 0;
    }

    /// Checks the parts that can be wrong without anyone noticing.
    static int Check()
    {
        (bool Right, string What)[] checks =
        [
            (TopBar.DayMonth("M/d/yyyy") == "MM/dd", "US date"),
            (TopBar.DayMonth("dd/MM/yyyy") == "dd/MM", "European date"),
            (TopBar.DayMonth("yyyy-MM-dd") == "MM-dd", "ISO date"),
            (TopBar.DayMonth("d.M.yyyy") == "dd.MM", "German date"),
            (TopBar.HourMinute("h:mm tt") == "h:mm", "12-hour time"),
            (TopBar.HourMinute("HH:mm") == "HH:mm", "24-hour time"),
            (TopBar.HourMinute("tt h:mm") == "h:mm", "time with AM first"),
            (Weather.IsTemperature("47°F") && Weather.IsTemperature("-3°C") && Weather.IsTemperature("8°"), "temperature"),
            (!Weather.IsTemperature("Clear") && !Weather.IsTemperature("Stocks up 3%"), "not a temperature"),
            (Weather.Picture("Clear", true) == "ClearNightV3" && Weather.Picture("Sunny", false) == "SunnyDayV3", "clear sky"),
            (Weather.Picture("Mostly cloudy", false) == "MostlyCloudyDayV2" && Weather.Picture("Partly cloudy", true) == "PartlyCloudyNightV2", "clouds"),
            (Weather.Picture("Light rain showers", false) == "LightRainShowerDay" && Weather.Picture("Heavy rain", false) == "ModerateRainV2" && Weather.Picture("Snow", true) == "LightSnowV2", "rain and snow"),
            (Weather.Picture("Something new", false) == "CloudyV3", "unknown weather"),
            (Apps.Key(@"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\winver.exe") == Path.Combine(Environment.SystemDirectory, "winver.exe").ToLowerInvariant(), "known folder"),
            (Apps.Key("MSEdge") == "msedge", "app id"),
            (Dimmed(200, 100, 0, 128) is [100, 50, 0, 128] && Dimmed(100, 50, 0, 128) is [100, 50, 0, 128] && Dimmed(9, 8, 7, 0) is [9, 8, 7, 255], "icon edges"),
        ];
        static byte[] Dimmed(params byte[] pixel) { Apps.Premultiply(pixel); return pixel; }
        var wrong = checks.Where(check => !check.Right).Select(check => check.What).ToList();
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, "check.txt"), wrong.Count == 0 ? $"All {checks.Length} checks passed" : "Wrong: " + string.Join(", ", wrong));
        return wrong.Count;
    }
}

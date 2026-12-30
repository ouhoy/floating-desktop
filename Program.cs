using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.Win32;

namespace FloatingDesktop;

static class Program
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FloatingDesktop");

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--check"]) return Check();
        if (args is ["--start-guard", var app]) return Process.Start(Environment.ProcessPath!, $"--guard {app}").Id;
        if (args is ["--guard", var id]) return Guard(int.Parse(id));

        using var only = new Mutex(true, "FloatingDesktop", out bool first);
        if (!first) return 0;
        new Thread(KeepGuard) { IsBackground = true, Name = "Guard" }.Start();
        Taskbar.Keep();
        Update.CleanUp();
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(_ =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                new App();
            });
        }
        finally { Taskbar.GiveBack(); }
        return 0;
    }

    /// The app's exit code when it wants to be started again.
    public const int Again = 77;

    /// There is always a second copy that watches this one. In between goes a third, which only tells the second one's number and ends: otherwise Task Manager would take the two for one app, and end both.
    static void KeepGuard()
    {
        while (true)
            try
            {
                using var between = Process.Start(Environment.ProcessPath!, $"--start-guard {Environment.ProcessId}");
                between.WaitForExit();
                using var guard = Process.GetProcessById(between.ExitCode);
                guard.WaitForExit();
            }
            catch (ArgumentException) { Thread.Sleep(1000); } // already gone
            catch (System.ComponentModel.Win32Exception) { return; } // the exe was moved
    }

    /// Waits for the app to end, even by a crash, and then brings the normal taskbar back.
    static int Guard(int id)
    {
        uint code = 0;
        try
        {
            var app = Process.GetProcessById(id);
            using var handle = app.SafeHandle; // ExitCode only works for whoever started the program
            app.WaitForExit();
            PInvoke.GetExitCodeProcess(handle, out code);
        }
        catch (ArgumentException) { } // already gone
        if (code == Again)
            try
            {
                using var next = Process.Start(Environment.ProcessPath!);
                if (!next.WaitForExit(10_000) || next.ExitCode is 0 or Again) return 0; // it runs, and has a guard of its own
            }
            catch (System.ComponentModel.Win32Exception) { } // the file was moved, or a virus scanner blocks it
        Taskbar.GiveBack();
        return 0;
    }

    /// Checks the parts that can be wrong without anyone noticing.
    static int Check()
    {
        (bool Right, string What)[] checks =
        [
            (TopBar.Letters(["ENG"]) == "A" && TopBar.Letters(["FRA"]) == "FR" && TopBar.Letters(["ENG", "UK"]) == "UK" && TopBar.Letters(["\u0639"]) == "\u0639", "keyboard language"),
            (Tray.IsSymbol([255, 255, 255, 255, 64, 64, 64, 128, 0, 0, 0, 0]) && !Tray.IsSymbol([0, 0, 255, 255]) && !Tray.IsSymbol([0, 0, 0, 255, 255, 255, 255, 255]), "one-colour icon"),
            (Update.Newer("v0.10.0", new(0, 9, 1)) == new Version(0, 10, 0) && Update.Newer("v0.4.2", new(0, 4, 2, 0)) == null && Update.Newer("draft", new(0, 1)) == null, "newer version"),
            (Weather.Read("Widgets 48°F Mostly cloudy") == ("48°F", "Mostly cloudy") && Weather.Read("-3°C Snow") == ("-3°C", "Snow"), "temperature"),
            (Weather.Read("Widgets Stocks up 3%") == null && Weather.Read("Widgets 48°") == null, "not a temperature"),
            (Weather.Picture("Clear", true) == "ClearNightV3" && Weather.Picture("Sunny", false) == "SunnyDayV3", "clear sky"),
            (Weather.Picture("Mostly cloudy", false) == "MostlyCloudyDayV2" && Weather.Picture("Partly cloudy", true) == "PartlyCloudyNightV2", "clouds"),
            (Weather.Picture("Light rain showers", false) == "LightRainShowerDay" && Weather.Picture("Heavy rain", false) == "ModerateRainV2" && Weather.Picture("Snow", true) == "LightSnowV2", "rain and snow"),
            (Weather.Picture("Something new", false) == "CloudyV3", "unknown weather"),
            (Apps.Key(@"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\winver.exe") == Path.Combine(Environment.SystemDirectory, "winver.exe").ToLowerInvariant(), "known folder"),
            (Apps.Key("MSEdge") == "msedge", "app id"),
            (Dimmed(200, 100, 0, 128) is [100, 50, 0, 128] && Dimmed(100, 50, 0, 128) is [100, 50, 0, 128] && Dimmed(9, 8, 7, 0) is [9, 8, 7, 255], "icon edges"),
            (Dock.Ordered(null, ["a", "b"]) is ["a", "b"] && Dock.Ordered(["x", "a", "y", "z", "b"], ["b", "c", "a"]) is ["x", "b", "c", "a", "y", "z"], "order of the icons"),
            (AppPanels.Under(new(2358, 1323, 3002, 1632), 2300, 3024, 96, 1654, 2) is (1978, 118) && AppPanels.Under(new(2358, 1323, 3002, 1632), 2900, 3024, 96, 1654, 2) is (2358, 118)
                && AppPanels.Under(new(2000, 1000, 2600, 1702), 2300, 3024, 96, 1654, 2) is (2000, 120) && AppPanels.Under(new(2358, 900, 3002, 1300), 2300, 3024, 96, 1654, 2) == null
                && AppPanels.Under(new(100, 1323, 700, 1632), 2300, 3024, 96, 1654, 2) == null, "panel under its icon"),
        ];
        static byte[] Dimmed(params byte[] pixel) { Apps.Premultiply(pixel); return pixel; }
        var wrong = checks.Where(check => !check.Right).Select(check => check.What).ToList();
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, "check.txt"), wrong.Count == 0 ? $"All {checks.Length} checks passed" : "Wrong: " + string.Join(", ", wrong));
        return wrong.Count;
    }
}

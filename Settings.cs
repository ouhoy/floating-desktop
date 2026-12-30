using System.Text.Json;
using Microsoft.Win32;

namespace FloatingDesktop;

/// What the user has chosen in the app's own panel, kept in a small file.
sealed class Settings
{
    static readonly string Kept = Path.Combine(Program.Folder, "settings.json");

    public static readonly Settings Now = Load();
    /// Something in here changed.
    public static event Action Changed = () => { };

    /// The dock, compared to the taskbar: 1 is the same size.
    public double DockSize { get; set => field = Math.Clamp(value, Dock.Smallest, Dock.Largest); } = 1;
    public bool DockMagnifies { get; set; }
    public bool DockIsWide { get; set; }
    public bool DockHides { get; set; }
    public bool DockHidesOnlyForWindows { get; set; }
    public bool DockHidesForFullScreen { get; set; } = true;
    public bool BarIsBlurred { get; set; }
    public bool BarHides { get; set; }
    public bool BarShowsWeather { get; set; } = true;
    public bool ClockShowsDate { get; set; } = true;
    public bool ClockShowsSeconds { get; set; }
    public bool ClockHas12Hours { get; set; }
    /// The icons in the top bar from left to right, from the first one the user drags.
    public List<string>? BarOrder { get; set; }

    static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(Kept)) ?? new(); }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or JsonException) { return new(); } // the first start, or a damaged file
    }

    /// quietly: nothing has to look different now.
    public void Save(bool quietly = false)
    {
        try { File.WriteAllText(Kept, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException) { } // the choice holds until the app ends
        if (!quietly) Changed();
    }

    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "Floating Desktop";
    const string Switches = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"; // the ones in Task Manager and in Settings

    /// Windows' own list of what starts with it is the only place for this.
    public static bool StartsWithWindows
    {
        get
        {
            using RegistryKey? list = Registry.CurrentUser.OpenSubKey(Run), switches = Registry.CurrentUser.OpenSubKey(Switches);
            return list?.GetValue(Name) is string command && command.Contains(Environment.ProcessPath!, StringComparison.OrdinalIgnoreCase)
                && !(switches?.GetValue(Name) is byte[] { Length: > 0 } off && off[0] % 2 == 1);
        }
        set
        {
            using RegistryKey list = Registry.CurrentUser.CreateSubKey(Run), switches = Registry.CurrentUser.CreateSubKey(Switches);
            if (value) list.SetValue(Name, $"\"{Environment.ProcessPath}\""); else list.DeleteValue(Name, false);
            switches.DeleteValue(Name, false); // without one it is on
        }
    }
}

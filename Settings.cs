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
    public double DockSize { get; set; } = 1;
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
        File.WriteAllText(Kept, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        if (!quietly) Changed();
    }

    const string Run = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", Name = "Floating Desktop";

    /// Windows' own list of what starts with it is the only place for this.
    public static bool StartsWithWindows
    {
        get => Registry.GetValue(Run, Name, null) is string command && command.Contains(Environment.ProcessPath!, StringComparison.OrdinalIgnoreCase);
        set
        {
            if (value) Registry.SetValue(Run, Name, $"\"{Environment.ProcessPath}\"");
            else using (var list = Registry.CurrentUser.OpenSubKey(Run[(Run.IndexOf('\\') + 1)..], true)) list?.DeleteValue(Name, false);
        }
    }
}

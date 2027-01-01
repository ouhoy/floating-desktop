using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;
using static Windows.Win32.UI.Input.KeyboardAndMouse.MOUSE_EVENT_FLAGS;

namespace FloatingDesktop;

public partial class App : Application
{
    public static new App Current => (App)Application.Current;

    readonly WINEVENTPROC onEvent; // kept here so that it is not cleaned up while Windows still calls it
    readonly List<IDisposable> hooks = [];
    DispatcherQueueTimer? soon, clock;
    TopBar? top;
    Dock? dock;
    Preview? preview;
    bool reading, again, filled, taskbarHides;
    int seconds, oldScale;

    public App()
    {
        InitializeComponent();
        onEvent = OnEvent;
        UnhandledException += (_, problem) =>
        {
            problem.Handled = true; // a taskbar that is slightly wrong is better than one that is gone
            File.AppendAllText(Path.Combine(Program.Folder, "problems.txt"), $"{DateTime.Now:u} {problem.Exception}\n");
        };
    }

    /// The taskbar has its own light or dark setting, apart from the one for apps.
    public static bool Light => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 1) is not 0;

    protected override void OnLaunched(LaunchActivatedEventArgs start)
    {
        Directory.CreateDirectory(Program.Folder);
        var main = DispatcherQueue.GetForCurrentThread();
        AppPanels.Start();
        Fade.Start();
        PInvoke.ImmDisableIME(0); // the first window would own its helper window, and then could not be on top of others
        Tray.Start(() => main.TryEnqueue(() => top?.ShowTray()));
        Panels.Start();
        preview = new Preview();
        top = new TopBar(preview);
        dock = new Dock(preview);
        Taskbar.Hide();
        top.AppWindow.Show(false);
        dock.AppWindow.Show(false);

        Hook(PInvoke.EVENT_SYSTEM_FOREGROUND, PInvoke.EVENT_SYSTEM_FOREGROUND);
        Hook(PInvoke.EVENT_OBJECT_CREATE, PInvoke.EVENT_OBJECT_HIDE);
        Hook(PInvoke.EVENT_OBJECT_CLOAKED, PInvoke.EVENT_OBJECT_UNCLOAKED);

        soon = DispatcherQueue.GetForCurrentThread().CreateTimer();
        soon.Interval = TimeSpan.FromMilliseconds(60);
        soon.IsRepeating = false;
        soon.Tick += (_, _) =>
        {
            dock.Refresh();
            if (!Taskbar.Speaks) Refresh();
        };
        Taskbar.Changed += () => main.TryEnqueue(Refresh);
        clock = DispatcherQueue.GetForCurrentThread().CreateTimer();
        clock.Interval = TimeSpan.FromSeconds(1);
        clock.Tick += (_, _) =>
        {
            clock.Interval = TimeSpan.FromMilliseconds(1005 - DateTime.Now.Millisecond); // right after the second changes
            top.Tick();
            if (++seconds % (Taskbar.Speaks ? 30 : 3) == 0) Refresh(); // 30: just in case
            if (seconds % 5 == 0 && top.AppWindow.IsVisible) Panels.Prepare(); // while the taskbar is away, it tells nothing new, such as the battery
            oldScale = top.HasOldScale ? oldScale + 1 : 0;
            if (oldScale == 2) Quit(startAgain: true); // new windows are the only way to the new scale
        };
        clock.Start();
        Settings.Changed += OnChoices;
        OnSettings();
        OnChoices();
        Refresh();
    }

    void Hook(uint from, uint to) => hooks.Add(PInvoke.SetWinEventHook(from, to, null, onEvent, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT | PInvoke.WINEVENT_SKIPOWNPROCESS));

    void OnEvent(HWINEVENTHOOK hook, uint what, HWND window, int part, int child, uint thread, uint time)
    {
        if (part == 0 && child == 0 && !window.IsNull && !soon!.IsRunning) soon.Start();
    }

    /// Reads the real taskbar again and shows what changed.
    public async void Refresh()
    {
        again = reading;
        if (reading || dock == null) return;
        reading = true;
        try
        {
            do
            {
                again = false;
                if (await Task.Run(Taskbar.Read) is { } contents)
                {
                    dock!.Show(contents.Apps);
                    top!.Show(contents);
                    if (!filled)
                    {
                        filled = true;
                        OnChoices();
                    }
                }
                else if (!filled)
                {
                    again = true; // the dock is still empty
                    Panels.Prepare(); // Windows empties a taskbar that hides itself until it comes out again
                }
                if (again) await Task.Delay(200); // Explorer reports each of hundreds of changes when its taskbar has changed sides, and only gets to it while nobody reads
            } while (again);
        }
        finally { reading = false; }
    }

    /// Light or dark mode, the wallpaper or the region may have changed.
    public void OnSettings()
    {
        dock?.SetLight(Light);
        preview?.SetLight(Light);
        top?.OnChoices();
    }

    /// The user changed something in the app's panel.
    void OnChoices()
    {
        top!.OnChoices();
        dock!.OnChoices();
        if (!filled || taskbarHides == Settings.Now.DockHides) return; // once it hides itself, Windows empties it, and the dock reads it first
        bool hides = taskbarHides = Settings.Now.DockHides;
        Task.Run(() => Taskbar.HidesItself = hides); // or the invisible taskbar would keep the place clear. It takes a moment to answer.
    }

    public void OpenSettings() => top!.OpenSettings();

    public void Quit(bool startAgain = false)
    {
        foreach (var hook in hooks) hook.Dispose(); // first, or the returning taskbar would set things off again
        clock!.Stop();
        soon!.Stop();
        Panels.Stop();
        top!.Release();
        dock!.Release();
        if (startAgain) Environment.Exit(Program.Again); // the guard does the rest
        Taskbar.GiveBack();
        Environment.Exit(0); // Exit() leaves the program running without windows
    }

    /// Presses keys as if on the keyboard, all down and then all up again.
    internal static void Press(params VIRTUAL_KEY[] keys) => Send([.. keys.Select(key => Key(key, 0)), .. keys.Reverse().Select(key => Key(key, KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP))]);

    internal static void Nudge() => Send(new INPUT { type = INPUT_TYPE.INPUT_MOUSE, Anonymous = { mi = { dwFlags = MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE } } });

    /// The pointer goes there, clicks, and is back at once, which nobody sees.
    internal static void RightClick(int x, int y)
    {
        PInvoke.GetCursorPos(out var from);
        var (down, up) = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_SWAPBUTTON) == 0 ? (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP) : (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP);
        Send(Mouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE, x, y), Mouse(down), Mouse(up), Mouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE, from.X, from.Y));
    }

    static INPUT Mouse(MOUSE_EVENT_FLAGS what, int x = 0, int y = 0) => new()
    {
        type = INPUT_TYPE.INPUT_MOUSE,
        Anonymous = { mi = { dwFlags = what, dx = Across(x, SYSTEM_METRICS_INDEX.SM_CXSCREEN), dy = Across(y, SYSTEM_METRICS_INDEX.SM_CYSCREEN) } },
    };

    /// Windows counts 65536 steps across the screen.
    static int Across(int pixel, SYSTEM_METRICS_INDEX size) => (int)((pixel + 0.5) * 65536 / PInvoke.GetSystemMetrics(size));

    internal static void Release(VIRTUAL_KEY key) => Send(Key(key, KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP));

    static INPUT Key(VIRTUAL_KEY key, KEYBD_EVENT_FLAGS flags) => new() { type = INPUT_TYPE.INPUT_KEYBOARD, Anonymous = { ki = { wVk = key, dwFlags = flags, dwExtraInfo = Keys.Ours } } };

    static void Send(params INPUT[] inputs) => PInvoke.SendInput(inputs, System.Runtime.CompilerServices.Unsafe.SizeOf<INPUT>());
}

static class Fonts
{
    public static readonly Microsoft.UI.Xaml.Media.FontFamily Symbols = new("Segoe Fluent Icons");
    public static readonly Microsoft.UI.Xaml.Media.FontFamily Text = new("Segoe UI Variable");
    /// The wide battery comes from a font in the taskbar's own folder. WinUI only loads fonts from next to the app, so it is copied there from this PC.
    public static readonly Microsoft.UI.Xaml.Media.FontFamily? Battery = FromTaskbar();

    static Microsoft.UI.Xaml.Media.FontFamily? FromTaskbar()
    {
        const string name = "Sysbatt.ttf";
        string copy = Path.Combine(AppContext.BaseDirectory, name);
        try
        {
            if (!File.Exists(copy)) File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"SystemApps\MicrosoftWindows.Client.Core_cw5n1h2txyewy\SystemTray\Assets", name), copy);
            return new($"ms-appx:///{copy.Replace('\\', '/')}#SysBatt Fluent Icons"); // the full path, because the one-file exe unpacks itself somewhere else
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException) { return null; } // an older Windows, with its battery in the normal icon font
    }

    /// Wi-Fi, volume and battery are wide and low. Everything else fills a square, and looks bigger next to them unless it is drawn a little smaller.
    public static bool IsLow(string text) => IsBattery(text) || text.Length == 1 && text[0] is '\uE701' or >= '\uE871' and <= '\uE874' or >= '\uEC3B' and <= '\uEC3F' or >= '\uE992' and <= '\uE995' or '\uEBC5' or '\uE74F';

    /// Microphone, location or both: an app is using them right now.
    public static bool IsPrivacy(string text) => text.Length == 1 && "\uE361\uE720\uEC71\uE37A\uE81D\uF47F".Contains(text[0]);

    public static bool IsBattery(string text) => text.Length == 1 && text[0] is '\uE317' or '\uEB1A' or '\uF1E8' or >= '\uF849' and <= '\uF851' or >= '\uF8D0' and <= '\uF8EC';
}

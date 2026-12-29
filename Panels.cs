using System.Diagnostics;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace FloatingDesktop;

/// Start, quick settings, notifications and the right-click menus are Windows' own. They open where the normal taskbar is;
/// this moves them next to the dock and the top bar as they appear.
static class Panels
{
    /// In pixels: where the dock starts and the top bar ends.
    public static int DockTop, BarBottom;
    /// The middle of the dock's Start button.
    public static int StartX;
    public static double Scale = 1;

    static readonly WINEVENTPROC onEvent = OnEvent; // kept here so that it is not cleaned up while Windows still calls it
    static readonly List<IDisposable> hooks = [];
    static readonly HashSet<uint> watched = [];
    static readonly Dictionary<HWND, RECT> before = []; // where Windows had them, for when the app quits
    static readonly Dictionary<string, int> heights = []; // of the panels under the top bar, last time they were open
    static (int X, bool Below) anchor;
    static (int X, int Y) shift, submenu; // of the Start button's right-click menu
    static long anchored;
    static HWND menu, user; // the menu that is open, and the last window in front that is not a part of the desktop
    const string Overflow = "TopLevelWindowForOverflowXamlIsland", Keyboards = "Shell_InputSwitchTopLevelWindow";

    public static void Start()
    {
        foreach (string kind in (string[])["Windows.UI.Core.CoreWindow", "ControlCenterWindow", Overflow, Keyboards]) // they exist before they open
            for (HWND window = default; !(window = PInvoke.FindWindowEx(default, window, kind, null)).IsNull;)
                Watch(ProcessOf(window));
        Watch(ProcessOf(Taskbar.Window));
        hooks.Add(PInvoke.SetWinEventHook(PInvoke.EVENT_OBJECT_SHOW, PInvoke.EVENT_OBJECT_SHOW, null, onEvent, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT));
        hooks.Add(PInvoke.SetWinEventHook(PInvoke.EVENT_OBJECT_UNCLOAKED, PInvoke.EVENT_OBJECT_UNCLOAKED, null, onEvent, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT));
        hooks.Add(PInvoke.SetWinEventHook(PInvoke.EVENT_SYSTEM_FOREGROUND, PInvoke.EVENT_SYSTEM_FOREGROUND, null, onEvent, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT));
    }

    public static void Stop()
    {
        foreach (var hook in hooks) hook.Dispose();
        foreach (var (window, place) in before) PInvoke.SetWindowPos(window, default, place.left, place.top, 0, 0, Move);
    }

    const SET_WINDOW_POS_FLAGS Move = SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE;

    /// The next menu that opens belongs above (or below) this spot.
    public static void Expect(int x, bool below) { anchor = (x, below); anchored = Environment.TickCount64; menu = default; }

    static unsafe void OnEvent(HWINEVENTHOOK hook, uint what, HWND window, int part, int child, uint thread, uint time)
    {
        if (part != 0 || child != 0 || window.IsNull) return;
        Span<char> text = stackalloc char[64];
        string kind = new(text[..PInvoke.GetClassName(window, text)]);
        if (what == PInvoke.EVENT_SYSTEM_FOREGROUND)
        {
            if (window == Taskbar.Window) GiveFocusBack();
            else if (kind is not ("Windows.UI.Core.CoreWindow" or "ControlCenterWindow" or Overflow or Keyboards or "XamlExplorerHostIslandWindow" or "WindowsDashboard" or "Windows.UI.Input.InputSite.WindowClass") && ProcessOf(window) != Environment.ProcessId) user = window;
            return;
        }
        if (kind is not ("Windows.UI.Core.CoreWindow" or "ControlCenterWindow" or Overflow or Keyboards or "Xaml_WindowedPopupClass")) return;
        uint process = ProcessOf(window);
        Watch(process);
        if (kind == "Xaml_WindowedPopupClass")
        {
            if (PInvoke.IsWindowVisible(window) && PInvoke.GetWindowThreadProcessId(window, null) == PInvoke.GetWindowThreadProcessId(Taskbar.Window, null) && !Open(PInvoke.FindWindow(Overflow, null))) PlacePopup(window);
            return;
        }
        Place(window, kind, process);
    }

    static unsafe uint ProcessOf(HWND window)
    {
        uint process;
        PInvoke.GetWindowThreadProcessId(window, &process);
        return process;
    }

    /// Windows moves its panels into place just before they show, and that is when to move them on, so that nobody sees them jump.
    static void Watch(uint process)
    {
        if (watched.Add(process)) hooks.Add(PInvoke.SetWinEventHook(PInvoke.EVENT_OBJECT_LOCATIONCHANGE, PInvoke.EVENT_OBJECT_LOCATIONCHANGE, null, onEvent, process, 0, PInvoke.WINEVENT_OUTOFCONTEXT));
    }

    /// Panels and menus leave the focus on the invisible taskbar when they close. Keys would then go nowhere, and it would show labels and previews of its own.
    static async void GiveFocusBack()
    {
        do await Task.Delay(300);
        while ((Open(menu) || menu.IsNull && Environment.TickCount64 - anchored < 1500) && PInvoke.GetForegroundWindow() == Taskbar.Window); // a menu that is open or still opening
        if (PInvoke.GetForegroundWindow() != Taskbar.Window || !PInvoke.IsWindowVisible(user)) return;
        App.Press(VIRTUAL_KEY.VK_NONAME); // Windows only lets the program that got the last input move the focus; no app reacts to this key
        PInvoke.SetForegroundWindow(user);
    }

    static unsafe void Place(HWND window, string kind, uint process)
    {
        PInvoke.GetWindowRect(window, out RECT now);
        if (now.Width < 40 || now.Height < 40) return;
        PInvoke.GetWindowRect(Taskbar.Window, out RECT taskbar);
        RECT free;
        PInvoke.SystemParametersInfo(SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETWORKAREA, 0, &free, 0);
        bool full = now.Height >= free.Height - 2; // as high as the free part of the screen: the panel is drawn inside it
        string program = Program(process);

        if (kind == "ControlCenterWindow" || (program == "ShellExperienceHost" && full)) Track(window, kind);
        else if (kind == Overflow || (kind == Keyboards || program == "ShellExperienceHost") && Environment.TickCount64 - anchored < 1500 && (menu.IsNull || menu == window))
        {
            menu = window;
            int x = Math.Clamp(anchor.X - now.Width / 2, 0, Math.Max(0, PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN) - now.Width));
            MoveTo(window, now, x, anchor.Below ? BarBottom : DockTop - now.Height);
        }
        else if (Math.Abs(now.bottom - taskbar.top) <= 2 && program is "StartMenuExperienceHost" or "SearchHost" or "ShellExperienceHost") MoveTo(window, now, now.left, DockTop - now.Height);
    }

    /// The right-click menu of Start, its submenu, or a label that the invisible taskbar shows for itself.
    static void PlacePopup(HWND window)
    {
        PInvoke.GetWindowRect(window, out RECT now);
        if (now.Height > 200 * Scale)
        {
            menu = window;
            int x = StartX - now.Width / 2, y = DockTop + (int)(6 * Scale) - now.Height; // part of the window is its shadow
            if (now.left == x && now.top == y) return;
            shift = (x - now.left, y - now.top);
            PInvoke.SetWindowPos(window, default, x, y, 0, 0, Move);
        }
        else if (!Open(menu)) PInvoke.ShowWindowAsync(window, SHOW_WINDOW_CMD.SW_HIDE);
        else if (now.left != submenu.X || now.top != submenu.Y) // where Windows put it, not where this did
        {
            submenu = (now.left + shift.X, now.top + shift.Y);
            PInvoke.SetWindowPos(window, default, submenu.X, submenu.Y, 0, 0, Move);
        }
    }

    static string Program(uint id)
    {
        try { return Process.GetProcessById((int)id).ProcessName; }
        catch (ArgumentException) { return ""; }
    }

    static void MoveTo(HWND window, RECT now, int x, int y)
    {
        if (now.left == x && now.top == y) return;
        before.TryAdd(window, now);
        PInvoke.SetWindowPos(window, default, x, y, 0, 0, Move);
    }

    static readonly HashSet<HWND> tracking = [];

    /// Quick settings and notifications hang from the top bar. They are drawn at the bottom of a tall window and grow upwards, so follow their height while they are open.
    static async void Track(HWND window, string kind)
    {
        if (heights.TryGetValue(kind, out int height)) Hang(window, height);
        if (!tracking.Add(window)) return;
        try
        {
            for (int i = 0; i < 6000 && Open(window); i++)
            {
                if (await Task.Run(() => Taskbar.PanelHeight(window)) is { } found && Open(window)) Hang(window, heights[kind] = found);
                await Task.Delay(i < 20 ? 15 : 60);
            }
        }
        finally { tracking.Remove(window); }
    }

    static unsafe bool Open(HWND window)
    {
        int cloaked = 0;
        PInvoke.DwmGetWindowAttribute(window, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, 4);
        return cloaked == 0 && PInvoke.IsWindowVisible(window);
    }

    static void Hang(HWND window, int height)
    {
        PInvoke.GetWindowRect(window, out RECT now);
        MoveTo(window, now, now.left, BarBottom + height - now.Height);
    }
}

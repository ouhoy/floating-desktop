using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;
using static Windows.Win32.UI.Input.KeyboardAndMouse.VIRTUAL_KEY;

namespace FloatingDesktop;

/// Start, quick settings, notifications and the right-click menus are Windows' own. They slide out of the edge of the screen where the taskbar is.
/// So the invisible taskbar goes to the top just before something opens under the top bar, and back to the bottom when that has closed.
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
    static readonly HashSet<HWND> panels = []; // Start, quick settings, ...: every one that has been open
    static readonly Dictionary<HWND, RECT> before = []; // where Windows had them, for when the app quits
    static readonly SemaphoreSlim moving = new(1);
    static int anchor;
    static (int X, int Y) shift, submenu; // of the Start button's right-click menu
    static long asked, opened, moved; // when something was last asked to open, when something last did, and when the taskbar last changed sides
    static HWND menu, user; // the menu that is open, and the last window in front that is not a part of the desktop
    const string Core = "Windows.UI.Core.CoreWindow", Quick = "ControlCenterWindow", Keyboards = "Shell_InputSwitchTopLevelWindow";

    public static void Start()
    {
        foreach (string kind in (string[])[Core, Quick, Keyboards]) // they exist before they open
            for (HWND window = default; !(window = PInvoke.FindWindowEx(default, window, kind, null)).IsNull;)
                Watch(ProcessOf(window));
        Watch(ProcessOf(Taskbar.Window));
        foreach (uint what in (uint[])[PInvoke.EVENT_OBJECT_SHOW, PInvoke.EVENT_OBJECT_UNCLOAKED, PInvoke.EVENT_SYSTEM_FOREGROUND])
            hooks.Add(PInvoke.SetWinEventHook(what, what, null, onEvent, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT));
        Keys.Start(DispatcherQueue.GetForCurrentThread());
    }

    public static void Stop()
    {
        foreach (var hook in hooks) hook.Dispose();
        foreach (var (window, place) in before) PInvoke.SetWindowPos(window, default, place.left, place.top, 0, 0, Move);
    }

    public const SET_WINDOW_POS_FLAGS Move = SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE;

    /// Opens something of Windows' own that belongs under the top bar. x: the middle of what was clicked. byTaskbar: it opens from the taskbar's own window.
    public static async void FromTop(int x, Action open, bool byTaskbar = false)
    {
        (anchor, menu) = (x, default);
        await Side(top: true, byTaskbar);
        long now = asked = Environment.TickCount64;
        open();
        // Once it has closed, or if nothing opens. Moving the taskbar while a panel is open would make the panel jump.
        do await Task.Delay(50);
        while (asked == now && (AnyOpen() || Environment.TickCount64 - now < (opened > now ? 250 : 1500))); // from one panel to the next there is a moment without any
        if (asked == now) await Side(top: false);
    }

    /// The mouse is on something that opens from the taskbar's own window: with the taskbar in place already, a click doesn't have to wait for it.
    public static void Prepare()
    {
        PInvoke.GetCursorPos(out var mouse); // a button can take a moment to notice that the mouse is gone
        if (mouse.Y < BarBottom && Environment.TickCount64 - asked > 500 && !AnyOpen()) FromTop(0, () => { });
    }

    /// Opens something that belongs above the dock.
    public static async void FromBottom(int x, Action open, bool byTaskbar = false)
    {
        (anchor, menu) = (x, default);
        await Side(top: false, byTaskbar);
        asked = Environment.TickCount64;
        open();
    }

    static bool AnyOpen() => panels.Any(Open);

    static async Task Side(bool top, bool settle = false)
    {
        await moving.WaitAsync();
        try
        {
            if (Taskbar.AtTop != top)
            {
                for (int i = 0; i < 40 && panels.FirstOrDefault(Open) is { IsNull: false } open; i++) // it would jump
                {
                    if (i % 20 == 0) Keys.Close(ClassOf(open) == Quick ? VK_A : VK_ESCAPE); // a second time if the first one only went back a page
                    await Task.Delay(15);
                }
                await Taskbar.MoveTo(top ? Taskbar.Top : Taskbar.Bottom);
                moved = Environment.TickCount64;
            }
            if (settle && moved + 250 - Environment.TickCount64 is var rest and > 0) await Task.Delay((int)rest); // while the taskbar still arranges itself, it closes its own menus again
        }
        finally { moving.Release(); }
    }

    static string ClassOf(HWND window)
    {
        Span<char> text = stackalloc char[64];
        return new(text[..PInvoke.GetClassName(window, text)]);
    }

    static unsafe void OnEvent(HWINEVENTHOOK hook, uint what, HWND window, int part, int child, uint thread, uint time)
    {
        if (part != 0 || child != 0 || window.IsNull) return;
        string kind = ClassOf(window);
        if (what == PInvoke.EVENT_SYSTEM_FOREGROUND)
        {
            if (window == Taskbar.Window) GiveFocusBack();
            else if (kind is not (Core or Quick or Keyboards or "XamlExplorerHostIslandWindow" or "WindowsDashboard" or "Windows.UI.Input.InputSite.WindowClass") && ProcessOf(window) != Environment.ProcessId) user = window;
            return;
        }
        uint process = ProcessOf(window);
        if (kind is not (Core or Quick or Keyboards or "Xaml_WindowedPopupClass")) return;
        Watch(process);
        if (kind != "Xaml_WindowedPopupClass") Place(window, kind, process);
        else if (PInvoke.IsWindowVisible(window) && PInvoke.GetWindowThreadProcessId(window, null) == PInvoke.GetWindowThreadProcessId(Taskbar.Window, null)) PlacePopup(window);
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
        while ((Open(menu) || menu.IsNull && Environment.TickCount64 - asked < 1500) && PInvoke.GetForegroundWindow() == Taskbar.Window); // a menu that is open or still opening
        if (PInvoke.GetForegroundWindow() != Taskbar.Window || !PInvoke.IsWindowVisible(user)) return;
        App.Press(VK_NONAME); // Windows only lets the program that got the last input move the focus; no app reacts to this key
        PInvoke.SetForegroundWindow(user);
    }

    static unsafe void Place(HWND window, string kind, uint process)
    {
        PInvoke.GetWindowRect(window, out RECT now);
        if (now.Width < 40 || now.Height < 40 || Program(process) is not ("ShellHost" or "ShellExperienceHost" or "StartMenuExperienceHost" or "SearchHost" or "explorer")) return;
        if (Program(process) == "ShellExperienceHost" && now.Height < (DockTop - BarBottom) * 3 / 4) return; // a notification that pops up; the list of all of them is taller
        if (panels.Add(window) | Open(window)) opened = Environment.TickCount64;

        int x = now.left, y = now.top;
        if (kind == Keyboards) // this list belongs to the button that opened it
        {
            menu = window;
            if (Taskbar.AtTop) y = BarBottom;
            x = Math.Clamp(anchor - now.Width / 2, 0, Math.Max(0, PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN) - now.Width));
        }
        PInvoke.GetWindowRect(Taskbar.Window, out RECT taskbar);
        if (!Taskbar.AtTop && Math.Abs(now.bottom - taskbar.top) <= 2) y = DockTop - now.Height;
        if (now.left == x && now.top == y) return;
        before.TryAdd(window, now);
        PInvoke.SetWindowPos(window, default, x, y, 0, 0, Move);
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

    static unsafe bool Open(HWND window)
    {
        int cloaked = 0;
        PInvoke.DwmGetWindowAttribute(window, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, 4);
        return cloaked == 0 && PInvoke.IsWindowVisible(window);
    }
}

/// The menus and panels that apps open from their icons in the top bar. A panel exists before it shows, and when it is moved then, nobody sees it jump.
/// To be quicker than the app, this has a thread of its own: the others wait for the taskbar at times, most of all when it changes sides because of a click.
static unsafe class AppPanels
{
    static readonly WINEVENTPROC onEvent = OnEvent; // kept here so that it is not cleaned up while Windows still calls it
    static readonly Dictionary<uint, IDisposable[]> hooks = []; // by program
    static readonly Dictionary<HWND, (RECT From, int Y, long Opened, int Again)> hung = []; // where the app put its panel, where it hangs, when it opened, and how often the app put it back

    static uint thread;

    public static void Start()
    {
        using var ready = new ManualResetEventSlim();
        new Thread(() =>
        {
            PInvoke.PeekMessage(out MSG message, default, 0, 0, 0); // from now on it can get messages
            thread = PInvoke.GetCurrentThreadId();
            ready.Set();
            while (PInvoke.GetMessage(out message, default, 0, 0) > 0)
                if (message.message == PInvoke.WM_APP) Add((uint)message.wParam.Value); else PInvoke.DispatchMessage(message);
        }) { IsBackground = true, Name = "AppPanels", Priority = ThreadPriority.Highest }.Start();
        ready.Wait();
    }

    /// From the moment a program has an icon.
    public static void Watch(uint process) => PInvoke.PostThreadMessage(thread, PInvoke.WM_APP, new(process), default);

    static void Add(uint process)
    {
        if (hooks.ContainsKey(process)) return;
        foreach (uint gone in hooks.Keys.Where(old => Tray.IconOf(old) == null).ToList())
        {
            foreach (var hook in hooks[gone]) hook.Dispose();
            hooks.Remove(gone);
        }
        IDisposable Hook(uint from, uint to) => PInvoke.SetWinEventHook(from, to, null, onEvent, process, 0, PInvoke.WINEVENT_OUTOFCONTEXT);
        hooks[process] = [Hook(PInvoke.EVENT_SYSTEM_FOREGROUND, PInvoke.EVENT_SYSTEM_FOREGROUND), Hook(PInvoke.EVENT_OBJECT_SHOW, PInvoke.EVENT_OBJECT_LOCATIONCHANGE), Hook(PInvoke.EVENT_OBJECT_UNCLOAKED, PInvoke.EVENT_OBJECT_UNCLOAKED)];
    }

    static void OnEvent(HWINEVENTHOOK hook, uint what, HWND window, int part, int child, uint thread, uint time)
    {
        if (part != 0 || child != 0 || what is not (PInvoke.EVENT_SYSTEM_FOREGROUND or PInvoke.EVENT_OBJECT_SHOW or PInvoke.EVENT_OBJECT_LOCATIONCHANGE or PInvoke.EVENT_OBJECT_UNCLOAKED)) return;
        uint process;
        PInvoke.GetWindowThreadProcessId(window, &process);
        var style = (WINDOW_STYLE)PInvoke.GetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
        if (style.HasFlag(WINDOW_STYLE.WS_CHILD) || window == Taskbar.Window || Tray.IconOf(process) is not { } icon) return;

        long now = Environment.TickCount64;
        bool known = hung.TryGetValue(window, out var last);
        if (known && what is PInvoke.EVENT_OBJECT_SHOW or PInvoke.EVENT_OBJECT_UNCLOAKED) hung[window] = last = last with { Opened = now, Again = 0 };
        RECT all, seen, again; // with and without the invisible border that many windows have
        do
        {
            PInvoke.GetWindowRect(window, &all);
            if (PInvoke.DwmGetWindowAttribute(window, DWMWINDOWATTRIBUTE.DWMWA_EXTENDED_FRAME_BOUNDS, &seen, (uint)sizeof(RECT)).Failed) seen = all;
            PInvoke.GetWindowRect(window, out again);
        } while (!again.Equals(all)); // the app moved it in between
        int most = (int)(16 * Panels.Scale); // one of the two can still be from before a move
        if (((int[])[seen.left - all.left, seen.top - all.top, all.right - seen.right, all.bottom - seen.bottom]).Any(border => border < 0 || border > most)) seen = all;
        bool button = Apps.HasButton(window);
        int x = seen.left, y = Panels.BarBottom;
        if (seen.top < Panels.BarBottom && seen.bottom > -Panels.BarBottom) // a menu at the mouse, or a panel above the icon
        {
            if (what != PInvoke.EVENT_OBJECT_SHOW || icon != Tray.Clicked || button && (style & WINDOW_STYLE.WS_CAPTION) == WINDOW_STYLE.WS_CAPTION || seen.Height < 24 || seen.Height > Panels.DockTop - Panels.BarBottom) return;
        }
        else
        {
            if (button || what != PInvoke.EVENT_SYSTEM_FOREGROUND && !known && !Tray.Answers(icon)) return; // a notification can come up in that corner too
            bool visible = PInvoke.IsWindowVisible(window), opening = now - last.Opened < 1000, back = all.Equals(last.From);
            if (what == PInvoke.EVENT_OBJECT_LOCATIONCHANGE && visible
                && (!known || PInvoke.GetAsyncKeyState((int)VK_LBUTTON) < 0 || !opening && !back && all.Width == last.From.Width && all.Height == last.From.Height)) return; // the user drags it
            if (back && last.Again > 5) return; // the app insists
            RECT free; // what apps go by: the screen without the bar and the dock
            PInvoke.SystemParametersInfo(SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETWORKAREA, 0, &free, 0);
            if (Under(seen, icon.Place.IsEmpty ? null : (icon.Place.left + icon.Place.right) / 2, free.right, Panels.BarBottom, free.bottom, Panels.Scale) is not { } place) return;
            (x, y) = place;
            if (known && opening && visible) y = Math.Max(y, last.Y); // an app that slides its panel in moves it again and again
            foreach (var gone in hung.Keys.Where(old => !PInvoke.IsWindow(old)).ToList()) hung.Remove(gone);
            hung[window] = (all, y, known ? last.Opened : now, back ? last.Again + 1 : 0);
        }
        // Without asking the app first: it is busy opening the panel, and would show it in the old place.
        PInvoke.SetWindowPos(window, default, all.left + x - seen.left, all.top + y - seen.top, 0, 0, Panels.Move | SET_WINDOW_POS_FLAGS.SWP_NOSENDCHANGING);
    }

    /// Many apps open their panel in the corner at the bottom, without looking where the taskbar is. This is the same place under the top bar, below the app's icon.
    /// Null if the panel is somewhere else.
    public static (int X, int Y)? Under(RECT panel, int? icon, int screen, int top, int bottom, double scale)
    {
        int near = (int)(40 * scale), below = bottom - panel.bottom, beside = screen - panel.right;
        bool corner = Math.Abs(beside) < near;
        if (below > near || panel.top > bottom + 200 * scale || panel.Height < 24 || panel.Height > bottom - top || !corner && !(panel.left <= icon && icon <= panel.right)) return null;
        if (below < 0) below = (int)(12 * scale); // it was made for the real taskbar, which is lower than the dock
        beside = Math.Max(0, beside);
        return (corner && icon is { } middle ? Math.Max(beside, Math.Min(middle - panel.Width / 2, screen - beside - panel.Width)) : panel.left, top + below);
    }
}

/// Notices when a panel is opened with the keyboard, so that the taskbar can go to the right edge first.
static unsafe class Keys
{
    public const nuint Ours = 0xF10A7; // marks the keys that this app presses itself
    /// The Windows key and a number, from 0 for the first app. Null leaves it to Windows.
    public static volatile Action<int>? Number;

    static readonly HOOKPROC onKey = OnKey; // kept here so that it is not cleaned up while Windows still calls it
    static DispatcherQueue main = null!;
    static bool alone; // no other key was pressed since the Windows key went down
    static VIRTUAL_KEY held; // the Windows key that is down
    static VIRTUAL_KEY taken; // the key that is down and was kept from Windows

    /// On a thread of its own: Windows holds back every key press until this has answered.
    public static void Start(DispatcherQueue queue)
    {
        main = queue;
        new Thread(() =>
        {
            using var hook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, onKey, null, 0);
            while (PInvoke.GetMessage(out MSG message, default, 0, 0) > 0) PInvoke.DispatchMessage(message);
        }) { IsBackground = true, Name = "Keys", Priority = ThreadPriority.Highest }.Start();
    }

    static LRESULT OnKey(int code, WPARAM w, LPARAM l)
    {
        var info = (KBDLLHOOKSTRUCT*)l.Value;
        return code == 0 && info->dwExtraInfo != Ours && Take((VIRTUAL_KEY)info->vkCode, w.Value is PInvoke.WM_KEYDOWN or PInvoke.WM_SYSKEYDOWN) ? new(1) : PInvoke.CallNextHookEx(default, code, w, l);
    }

    static bool Take(VIRTUAL_KEY key, bool down)
    {
        static bool Down(VIRTUAL_KEY key) => PInvoke.GetAsyncKeyState((int)key) < 0;
        if (key is VK_LWIN or VK_RWIN)
        {
            if (down && held == 0) alone = true;
            bool start = !down && alone && Taskbar.AtTop;
            held = down || start ? key : 0; // Windows doesn't know yet that it came up
            if (!start) return false;
            main.TryEnqueue(() => Panels.FromBottom(Panels.StartX, () => { LetGo(); App.Press(VK_LWIN); })); // Start would open at the top
            return true;
        }
        if (!down)
        {
            if (key != taken) return false;
            taken = 0;
            return true;
        }
        alone = false;
        if (key == taken) return true; // still held
        var number = key is >= VK_0 and <= VK_9 ? Number : null;
        if (held == 0 || number == null && key is not (VK_A or VK_N or VK_K or VK_P) || Down(VK_CONTROL) || Down(VK_SHIFT) || Down(VK_MENU)) return false; // quick settings, notifications, cast, project
        taken = key;
        App.Press(VK_NONAME); // or Windows would open Start when the Windows key comes up
        if (number != null) return main.TryEnqueue(() => number(key == VK_0 ? 9 : key - VK_1));
        main.TryEnqueue(() => Panels.FromTop(0, () => Shortcut(key)));
        return true;
    }

    /// The Windows key and another one, also when the user still holds the first.
    static void Shortcut(VIRTUAL_KEY key)
    {
        if (held != 0) App.Press(key); else App.Press(VK_LWIN, key);
    }

    /// Closes a panel: with the shortcut that opened it, or with Escape.
    public static void Close(VIRTUAL_KEY key)
    {
        if (key != VK_ESCAPE) { Shortcut(key); return; }
        LetGo(); // or it would be another shortcut
        App.Press(key);
    }

    /// The Windows key comes up without opening Start.
    static void LetGo()
    {
        if (held == 0) return;
        App.Press(VK_NONAME);
        App.Release(held);
        held = 0;
    }
}

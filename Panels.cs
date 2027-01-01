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
/// So the invisible taskbar goes to the top for the moment in which something opens under the top bar.
static class Panels
{
    public enum Kind { Start, Quick, Notices, Widgets }

    /// In pixels: where the dock starts and the top bar ends.
    public static int DockTop, BarBottom;
    /// The middle of the dock's Start button.
    public static Func<int> StartX = () => 0;
    public static double Scale = 1;
    /// A panel has opened or closed.
    public static Action<Kind, bool> Changed = (_, _) => { };

    static readonly WINEVENTPROC onEvent = OnEvent; // kept here so that it is not cleaned up while Windows still calls it
    static readonly List<IDisposable> hooks = [];
    static readonly HashSet<uint> watched = [];
    static readonly Dictionary<HWND, Kind> panels = []; // every one that has been open
    static readonly Dictionary<HWND, RECT> before = []; // where Windows had them, for when the app quits
    static readonly HashSet<HWND> followed = [];
    static readonly SemaphoreSlim moving = new(1);
    static int? menuX; // the middle of the icon that an app's menu belongs to
    static long asked, opened, moved; // when something was last asked to open, when something last did, and when the taskbar last changed sides
    static HWND menu, user, front; // the menu that is open, the window the user was in last, and what had the focus last, except for the bars
    static int presses; // of a mouse button on a bar
    static List<object> shut = []; // what the last press of a mouse button on a bar has closed
    const string Core = "Windows.UI.Core.CoreWindow", QuickWindow = "ControlCenterWindow", WidgetsWindow = "WindowsDashboard", Popup = "Xaml_WindowedPopupClass";

    public static void Start()
    {
        foreach (string kind in (string[])[Core, QuickWindow, WidgetsWindow]) // they exist before they open
            for (HWND window = default; !(window = PInvoke.FindWindowEx(default, window, kind, null)).IsNull;)
                Watch(ProcessOf(window));
        Watch(ProcessOf(Taskbar.Window));
        foreach (uint what in (uint[])[PInvoke.EVENT_OBJECT_SHOW, PInvoke.EVENT_OBJECT_UNCLOAKED, PInvoke.EVENT_SYSTEM_FOREGROUND])
            hooks.Add(PInvoke.SetWinEventHook(what, what, null, onEvent, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT));
        var front = PInvoke.GetForegroundWindow();
        if (IsUsers(front)) user = front;
        Keys.Start(DispatcherQueue.GetForCurrentThread());
        DispatcherQueue.GetForCurrentThread().TryEnqueue(() => { foreach (var window in Known()) if (Open(window)) Place(window, ClassOf(window), Program(window)); }); // open from before, when the bars are there
        Address("ms-actioncenter:", verb: "nothing"); // does nothing, but the first time takes Windows three times as long, and now that isn't the user's first click
    }

    public static void Stop()
    {
        foreach (var hook in hooks) hook.Dispose();
        foreach (var (window, place) in before) PInvoke.SetWindowPos(window, default, place.left, place.top, 0, 0, Move);
    }

    public const SET_WINDOW_POS_FLAGS Move = SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE;

    public static void OpenQuick() => FromTop(() => Address("ms-actioncenter:controlcenter/&showFooter=true", VK_A));
    public static void OpenNotices() => FromTop(() => Address("ms-actioncenter:", VK_N));

    /// Unlike the shortcut, this doesn't draw a frame around the first button, just like a click on the real taskbar.
    static void Address(string address, VIRTUAL_KEY key = default, string verb = "") => Task.Run(() =>
    {
        PInvoke.AllowSetForegroundWindow(uint.MaxValue); // any program: the panel, which has to notice a click elsewhere
        try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true, Verb = verb })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { if (key != default) App.Press(VK_LWIN, key); } // an older Windows
    });

    /// Opens something of Windows' own that belongs under the top bar.
    public static async void FromTop(Action open)
    {
        await Reach();
        await moving.WaitAsync();
        try
        {
            await Taskbar.MoveTo(Taskbar.Top);
            menuX = null;
            long top = asked = Environment.TickCount64;
            Fade.Arm();
            open();
            // Back before Windows makes room for the taskbar up there, which takes it a quarter of a second: every window would move. That is still better than a panel at the wrong edge, on a busy PC.
            while (opened < top && Environment.TickCount64 - top < 500) await Task.Delay(8);
            await Task.Delay(20);
            if (Taskbar.HidesItself && IsOpen(Kind.Quick)) return; // it only hides at the bottom, and that empties quick settings. Follow brings it back. The windows make room for it meanwhile.
            await Taskbar.MoveTo(Taskbar.Bottom);
            moved = Environment.TickCount64;
        }
        finally { moving.Release(); }
    }

    /// Quick settings lays out each of its pages for the edge the taskbar is on, not only the first one. Without this, a page opened from it would be outside of its window.
    /// Returns once the taskbar is there, mostly after 0.03 s. Windows holds back the click or key until then, because quick settings can look at the taskbar at once.
    public static void TurnPage()
    {
        if (Taskbar.HidesItself && Taskbar.AtTop) return; // it stays there
        var there = new TaskCompletionSource();
        Task.Run(async () =>
        {
            await moving.WaitAsync();
            try
            {
                await Taskbar.MoveTo(Taskbar.Top);
                there.SetResult();
                await Task.Delay(120);
                await Taskbar.MoveTo(Taskbar.Bottom); // soon enough, as above
                moved = Environment.TickCount64;
            }
            finally { moving.Release(); }
        });
        there.Task.Wait(200); // Windows would go on without an answer after 0.3 s
    }

    public static bool IsQuick(HWND window) => ClassOf(PInvoke.GetAncestor(window, GET_ANCESTOR_FLAGS.GA_ROOT)) == QuickWindow;

    /// Opens something that belongs above the dock. at: the middle of the icon whose menu it is, which opens from the taskbar's own window.
    public static async void FromBottom(Action open, int? at = null)
    {
        await Reach();
        await moving.WaitAsync(); // a menu that is still opening comes first
        try
        {
            (menu, menuX) = (default, at);
            if (at != null && (Taskbar.AtTop || Taskbar.IsAway)) // it hides itself, and a menu only opens from it when it is out. Changing sides brings it out.
            {
                await Taskbar.MoveTo(Taskbar.Top);
                await Taskbar.MoveTo(Taskbar.Bottom);
                moved = Environment.TickCount64;
            }
            if (at != null && moved + 250 - Environment.TickCount64 is var rest and > 0) await Task.Delay((int)rest); // while the taskbar still arranges itself, it closes its own menus again
        }
        finally { moving.Release(); }
        asked = Environment.TickCount64;
        Fade.Arm();
        open();
    }

    /// The right-click menu of an app. While the taskbar still arranges itself, it closes its own menus again, and on a busy PC that can take a while. Then it is asked once more.
    public static void AppMenu(string app, int at) => FromBottom(async () =>
    {
        int press = presses;
        for (int i = 0; i < 3 && !HasMenu && press == presses; i++)
        {
            long since = asked = Environment.TickCount64;
            await Taskbar.Menu("Appid: " + app);
            while (!HasMenu && Environment.TickCount64 - since < 700) await Task.Delay(20);
            await Task.Delay(200);
        }
    }, at);

    /// The right-click menu of Start. By the keys Windows and X it has a frame around its first line, and the letters in it work. For the mouse, Windows' own Start button comes under the dock's and gets the click.
    public static void StartMenu(bool byKeys = false)
    {
        if (clicking) missed = true; // this is our own click below: Windows put the taskbar back just then, so it came to the dock
        else FromBottom(() => OpenStartMenu(byKeys), 0);
    }

    static bool clicking, missed;

    static async void OpenStartMenu(bool byKeys)
    {
        // When the taskbar gets the focus it goes back to its own place, so that has to be over. Windows doesn't always give it the first time.
        for (int i = 0; i < 20 && PInvoke.GetForegroundWindow() != Taskbar.Window; i++)
        {
            Focus(Taskbar.Window);
            await Task.Delay(8);
        }
        bool focused = PInvoke.GetForegroundWindow() == Taskbar.Window;
        await moving.WaitAsync(); // the next panel has to wait until this menu is there
        try
        {
            int x = StartX(), y = DockTop + (int)(24 * Scale);
            await Task.Run(() => Taskbar.Shift(x));
            if (byKeys) App.Press(VK_LWIN, VK_X);
            else
                for (int i = 0; i < 10; i++)
                {
                    if (focused && PInvoke.GetForegroundWindow() != Taskbar.Window || PInvoke.GetAsyncKeyState((int)VK_LBUTTON) < 0 || PInvoke.GetAsyncKeyState((int)VK_RBUTTON) < 0)
                    {
                        asked = 0; // the user has clicked elsewhere meanwhile
                        break;
                    }
                    Taskbar.TakeClicks();
                    if (Taskbar.IsAt(x, y))
                    {
                        (clicking, missed, asked) = (true, false, Environment.TickCount64);
                        App.RightClick(x, y);
                        while (menu.IsNull && !missed && Environment.TickCount64 - asked < 1500)
                        {
                            Taskbar.StayShifted();
                            await Task.Delay(8);
                        }
                        clicking = false;
                        if (!missed) break;
                        Focus(Taskbar.Window); // the click has taken it
                    }
                    await Task.Delay(30); // Windows is still arranging the taskbar and has put it back
                    await Task.Run(() => Taskbar.Shift(x));
                }
            while (menu.IsNull && Environment.TickCount64 - asked < 1500)
            {
                Taskbar.StayShifted();
                await Task.Delay(8);
            }
            if (!byKeys)
            {
                Taskbar.Hide(); // can send it back to its own place, so not before the menu is in its place
                Tray.GoInFront();
            }
            for (int i = 0; i < 5 && focused && Open(menu) && PInvoke.GetForegroundWindow() != Taskbar.Window; i++) // the user clicked elsewhere just before it opened. It only closes when it loses the focus, so it needs to have it first.
            {
                Focus(Taskbar.Window);
                await Task.Delay(50);
                Focus(Back);
                await Task.Delay(100);
            }
        }
        finally { moving.Release(); }
        while (menu.IsNull && Environment.TickCount64 - asked < 1500 || Open(menu)) await Task.Delay(60); // or the next one, when it was asked for meanwhile
        await moving.WaitAsync();
        try { Taskbar.ShiftBack(); }
        finally { moving.Release(); }
    }

    /// The mouse is on the top bar. A taskbar that hides itself takes a moment to come out, and now a click doesn't have to wait for it.
    public static async void Prepare()
    {
        if (!Taskbar.IsAway || !moving.Wait(0)) return;
        try { await Taskbar.MoveTo(Taskbar.Top); await Taskbar.MoveTo(Taskbar.Bottom); }
        finally { moved = Environment.TickCount64; moving.Release(); }
    }

    /// The right-click menu of something in the dock is open.
    public static bool HasMenu => !menu.IsNull && Open(menu);
    public static bool HasPanel => panels.Keys.Any(Open);
    public static bool IsOpen(Kind kind) => panels.Any(panel => panel.Value == kind && Open(panel.Key));

    /// A mouse button went down on the top bar or the dock. As with the real taskbar, that closes whatever is open, and the focus goes back to the window the user was in. own: a menu of the bars' own that is open.
    public static unsafe void Dismiss(object? own)
    {
        if (clicking) return; // it is not the user's
        presses++;
        var open = panels.Where(panel => Open(panel.Key)).ToList();
        var just = Fade.Pressed();
        shut = [.. panels.Where(panel => Open(panel.Key) || just.Contains(panel.Key)).Select(panel => (object)panel.Value).Distinct()];
        if (own != null) shut.Add(own);
        if (Open(front) && !IsUsers(front) && Tray.IconOf(ProcessOf(front)) is { } icon) shut.Add(icon);

        var now = PInvoke.GetForegroundWindow();
        if (ProcessOf(now) == Environment.ProcessId) { owed = own == null; return; } // the click has just taken it from a panel, or a menu of our own closes now
        panels.TryGetValue(now, out var focused);
        var unaware = open.Where(panel => !panels.ContainsKey(now) || panel.Value != focused).ToList();
        foreach (var (window, _) in unaware) Focus(window); // a panel closes when it loses the focus, so it needs to have it first
        if (unaware.Count > 0 || !IsUsers(now)) { Focus(Back); return; }
        var state = new GUITHREADINFO { cbSize = (uint)sizeof(GUITHREADINFO) };
        PInvoke.GetGUIThreadInfo(PInvoke.GetWindowThreadProcessId(now, null), &state);
        bool menuOpen = (state.flags & (GUITHREADINFO_FLAGS.GUI_INMENUMODE | GUITHREADINFO_FLAGS.GUI_POPUPMENUMODE | GUITHREADINFO_FLAGS.GUI_SYSTEMMENUMODE)) != 0
            || PInvoke.GetWindow(now, GET_WINDOW_CMD.GW_ENABLEDPOPUP) is { IsNull: false } popup && popup != now;
        if (!menuOpen) return;
        Focus(Taskbar.Window); // a menu of the user's window only closes when the focus really goes
        Focus(now);
    }

    static bool owed; // the focus, to the window the user was in

    /// Gives the focus back after a click on a bar. Not in the middle of the click: WinUI can lose the rest of it then, and nothing would open.
    public static void Settle()
    {
        if (owed && ProcessOf(PInvoke.GetForegroundWindow()) == Environment.ProcessId) Focus(Back);
        owed = false;
    }

    static HWND Back => PInvoke.IsWindowVisible(user) && !PInvoke.IsIconic(user) ? user : PInvoke.GetShellWindow();

    /// Windows only lets the program that got the last input move the focus. So this makes some: the mouse moves by nothing. After a key, panels would draw a frame around their first button.
    public static void Focus(HWND window)
    {
        App.Nudge();
        PInvoke.SetForegroundWindow(window);
    }

    static readonly uint Hello = PInvoke.RegisterWindowMessage("FloatingDesktopHello"); // means nothing to any program

    /// While a program with an administrator's rights has the focus, such as Task Manager, Windows ignores what this app presses and opens. The desktop takes the focus from it first.
    static async Task Reach()
    {
        Settle();
        for (long since = Environment.TickCount64; HasPanel && !panels.ContainsKey(PInvoke.GetForegroundWindow()) && Environment.TickCount64 - since < 300;) await Task.Delay(8); // one that is still closing takes the next one with it
        if (shut.Contains(Kind.Notices)) await Task.Delay(150); // these do so for a moment after they are gone
        if (PInvoke.PostMessage(PInvoke.GetForegroundWindow(), Hello, 0, 0)) return;
        var (desktop, before) = (PInvoke.GetShellWindow(), user);
        for (int i = 0; i < 20 && front != desktop; i++)
        {
            Focus(desktop);
            await Task.Delay(8);
        }
        user = before; // it gets the focus back
    }

    /// Whether this was open until the mouse button went down, so that the click only closes it.
    public static bool WasOpen(object what) => shut.Contains(what);

    /// The desktop, or a window that has a button on the taskbar, or a dialog of one. Not a panel or a menu.
    static bool IsUsers(HWND window) => window == PInvoke.GetShellWindow() || ClassOf(window) is var kind && kind == "WorkerW" || kind is not (Core or QuickWindow or WidgetsWindow) && Apps.HasButton(PInvoke.GetAncestor(window, GET_ANCESTOR_FLAGS.GA_ROOTOWNER));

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
            if (ProcessOf(window) == Environment.ProcessId) return;
            front = window;
            bool users = IsUsers(window);
            Overlay.MayTakeFocus = !users;
            if (window == Taskbar.Window) GiveFocusBack(); else if (users) user = window;
            return;
        }
        if (kind is not (Core or QuickWindow or WidgetsWindow or Popup)) return;
        Watch(ProcessOf(window));
        if (kind != Popup) Place(window, kind, Program(window));
        else if (PInvoke.IsWindowVisible(window) && PInvoke.GetWindowThreadProcessId(window, null) == PInvoke.GetWindowThreadProcessId(Taskbar.Window, null)) PlacePopup(window);
    }

    public static unsafe uint ProcessOf(HWND window)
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
        Focus(user);
    }

    static void Place(HWND window, string kind, string program)
    {
        PInvoke.GetWindowRect(window, out RECT now);
        if (now.Width < 40 || now.Height < 40) return;
        if (KindOf(kind, program, now) is not { } known)
        {
            if (program != "ShellExperienceHost") return;
            int wide = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN), under = BarBottom - (int)(24 * Scale); // the window of a notification has 32 of space above it
            // A notification comes in from the right, above where the taskbar is. Their list is under the bar, and so are they.
            if (now.right >= wide)
            {
                if (now.top <= DockTop / 2) return;
                PInvoke.SetWindowRgn(window, PInvoke.CreateRectRgn(0, BarBottom - under, now.Width, DockTop), false); // that space would take the clicks of the top bar
                PInvoke.SetWindowPos(window, default, now.left, under, 0, 0, Move);
            }
            // The menu of an app opens above its button on the invisible taskbar, and that is somewhere else than its icon in the dock.
            else if (menuX is { } middle && (window == menu || Environment.TickCount64 - asked < 1500))
            {
                menu = window;
                int x = Math.Clamp(middle - now.Width / 2, 0, wide - now.Width), top = DockTop - now.Height; // not the top it has now: Windows is just changing that
                if ((now.left, now.top) != (x, top)) PInvoke.SetWindowPos(window, default, x, top, 0, 0, Move);
            }
            return;
        }
        panels[window] = known;
        if (Open(window)) { opened = Environment.TickCount64; Follow(window, known); }

        int y = RestOf(known, now);
        if (now.top == y || Fade.Moves(window)) return;
        before.TryAdd(window, now);
        PInvoke.SetWindowPos(window, default, now.left, y, 0, 0, Move);
    }

    static Kind? KindOf(string kind, string program, RECT place) => kind switch
    {
        QuickWindow => Kind.Quick,
        WidgetsWindow => Kind.Widgets,
        _ when program is "StartMenuExperienceHost" or "SearchHost" => Kind.Start,
        _ when program == "ShellExperienceHost" && place.Height >= (DockTop - BarBottom) * 3 / 4 => Kind.Notices, // less is a notification that pops up; the list of all of them is taller
        _ => null,
    };

    static int RestOf(Kind panel, RECT now) => panel switch
    {
        Kind.Widgets => BarBottom - (int)(8 * Scale),
        Kind.Quick or Kind.Notices => BarBottom - (int)Math.Round((panel == Kind.Quick ? 5 : 1) * Scale), // they bring 13 and 9 of space with them, widgets 16, and everything else under the bar has 8
        _ => DockTop - now.Height, // never by where it is now: Windows keeps the top when it changes the height, and where it was when it closed in the middle of its animation
    };

    // For Fade, which asks from its own thread.

    /// The windows of Windows' panels that are there all the time, open or not.
    public static List<HWND> Known()
    {
        var all = new List<HWND>();
        foreach (string kind in (string[])[Core, QuickWindow, WidgetsWindow])
            for (HWND window = default; !(window = PInvoke.FindWindowEx(default, window, kind, null)).IsNull;)
                if (kind != Core || Program(window) is "StartMenuExperienceHost" or "SearchHost" or "ShellExperienceHost") all.Add(window);
        return all;
    }

    /// Where a window of Windows' own belongs. Null for anything else.
    public static System.Drawing.Point? RestOf(HWND window, RECT now)
    {
        if (ClassOf(window) is not (Core or QuickWindow or WidgetsWindow)) return null;
        var panel = KindOf(ClassOf(window), Program(window), now) ?? Kind.Start; // the menu of an app is above the dock, too
        return new(panel == Kind.Notices ? PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN) - now.Width : now.left, RestOf(panel, now));
    }

    /// How it opens. Null for anything else, and for a notification that pops up.
    public static Fade.Way? WayOf(HWND window)
    {
        string kind = ClassOf(window), program = kind == Core ? Program(window) : "";
        if (kind != QuickWindow && kind != WidgetsWindow && program is not ("StartMenuExperienceHost" or "SearchHost" or "ShellExperienceHost")) return IsMenu(window) ? new(60, Closes: true) : null;
        PInvoke.GetWindowRect(window, out RECT now);
        return KindOf(kind, program, now) switch
        {
            Kind.Quick => new(0, (int)(-8 * Scale)),
            Kind.Start => new(0, (int)(8 * Scale), Closes: true),
            Kind.Notices => PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXVIRTUALSCREEN) + PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_XVIRTUALSCREEN) > PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN) ? new(60) : new(0, now.Width, Side: true), // not across another screen
            Kind.Widgets => new(100),
            _ => now.right >= PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN) ? null : new(0, (int)(8 * Scale), Closes: true), // an app's menu
        };
    }

    /// The right-click menu of Start, or a part of it.
    public static unsafe bool IsMenu(HWND window) => ClassOf(window) == Popup && PInvoke.GetWindowThreadProcessId(window, null) == PInvoke.GetWindowThreadProcessId(Taskbar.Window, null);

    public static bool HasSize(HWND window) => PInvoke.GetWindowRect(window, out RECT now) && now.Height > 0;

    /// Start and its search are two programs that open and close together.
    public static bool Belong(HWND one, HWND other) => IsStart(one) && IsStart(other);
    static bool IsStart(HWND window) => ClassOf(window) == Core && Program(window) is "StartMenuExperienceHost" or "SearchHost";

    static async void Follow(HWND window, Kind kind)
    {
        if (!followed.Add(window)) return;
        Changed(kind, true);
        await Task.Delay(100);
        for (int i = 0; i < 10 && Open(window) && IsUsers(PInvoke.GetForegroundWindow()); i++) // or it wouldn't notice a click elsewhere
        {
            Focus(window);
            await Task.Delay(50);
        }
        for (int left = 0; Open(window); await Task.Delay(60))
        {
            left = kind is Kind.Quick or Kind.Notices && IsUsers(PInvoke.GetForegroundWindow()) ? left + 1 : 0;
            if (left != 10) continue; // another panel had the focus while this one opened, and now that is gone: it would stay open for good
            Focus(window);
            await Task.Delay(50);
            if (PInvoke.GetForegroundWindow() == window) App.Press(VK_ESCAPE); // Windows wouldn't let this app take the focus away again
        }
        followed.Remove(window);
        if (!IsOpen(kind)) Changed(kind, false);
        if (kind != Kind.Quick || !Taskbar.HidesItself) return;
        do await Task.Delay(100); while (HasPanel || HasMenu || Environment.TickCount64 - asked < 1000 || Environment.TickCount64 - opened < 1000); // something that is just opening would close again
        await moving.WaitAsync();
        try { if (Taskbar.AtTop) await Taskbar.MoveTo(Taskbar.Bottom); }
        finally { moved = Environment.TickCount64; moving.Release(); }
    }

    /// The right-click menu of Start, its submenu, or a label that the invisible taskbar shows for itself.
    static void PlacePopup(HWND window)
    {
        PInvoke.GetWindowRect(window, out RECT now);
        if (now.Height == 0) return; // just made: hidden now, a menu would stay so
        if (now.Height > 200 * Scale) { if (now.top < DockTop - now.Height / 2) menu = window; } // it is at the taskbar first, then above it
        else if (!Open(menu) || ClassOf(menu) != Popup) PInvoke.ShowWindowAsync(window, SHOW_WINDOW_CMD.SW_HIDE);
    }

    static string Program(HWND window) => Path.GetFileNameWithoutExtension(Apps.Program(window)) ?? "";

    public static unsafe bool Open(HWND window)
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
        } while (PInvoke.GetWindowRect(window, out again) && !again.Equals(all)); // the app moved it in between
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

    static readonly HOOKPROC onKey = OnKey, onMouse = OnMouse; // kept here so that they are not cleaned up while Windows still calls them
    static uint thread;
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
            IDisposable? mouse = null;
            thread = PInvoke.GetCurrentThreadId();
            while (PInvoke.GetMessage(out MSG message, default, 0, 0) > 0)
                if (message.message != PInvoke.WM_APP) PInvoke.DispatchMessage(message);
                else if (message.wParam != 0) mouse ??= PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_MOUSE_LL, onMouse, null, 0);
                else { mouse?.Dispose(); mouse = null; }
        }) { IsBackground = true, Name = "Keys", Priority = ThreadPriority.Highest }.Start();
    }

    /// Something is open that a click may close. Only then, because each movement of the mouse waits for this too.
    public static void Watch(bool on) => PInvoke.PostThreadMessage(thread, PInvoke.WM_APP, on ? 1u : 0, 0);

    static LRESULT OnMouse(int code, WPARAM w, LPARAM l)
    {
        if (code == 0 && (uint)w.Value is PInvoke.WM_LBUTTONDOWN or PInvoke.WM_RBUTTONDOWN or PInvoke.WM_MBUTTONDOWN or PInvoke.WM_XBUTTONDOWN) Fade.Press(((MSLLHOOKSTRUCT*)l.Value)->pt);
        if (code == 0 && w.Value == PInvoke.WM_LBUTTONUP && Panels.IsQuick(PInvoke.WindowFromPoint(((MSLLHOOKSTRUCT*)l.Value)->pt))) Panels.TurnPage();
        return PInvoke.CallNextHookEx(default, code, w, l);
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
            if (!down && !Down(key)) return true; // LetGo has said so already
            if (down && held == 0) alone = true;
            bool start = !down && alone && Taskbar.AtTop;
            if (!down && alone && !start) Fade.Arm(); // Windows opens Start itself
            held = down || start ? key : 0; // Windows doesn't know yet that it came up
            if (!start) return false;
            main.TryEnqueue(() => Panels.FromBottom(() => { LetGo(); App.Press(VK_LWIN); })); // Start would open at the top
            return true;
        }
        if (down && (key is VK_ESCAPE or VK_RETURN)) Fade.Press(null);
        if (down && (key is VK_RETURN or VK_SPACE) && Panels.IsQuick(PInvoke.GetForegroundWindow())) Panels.TurnPage();
        if (!down)
        {
            if (key != taken) return false;
            taken = 0;
            return true;
        }
        if (held != 0 && !Down(held)) held = 0; // it came up where no hook sees it, such as on the lock screen
        alone = false;
        if (key == taken) return true; // still held
        var number = key is >= VK_0 and <= VK_9 ? Number : null;
        if (held == 0 || number == null && key is not (VK_A or VK_N or VK_K or VK_P or VK_X) || Down(VK_CONTROL) || Down(VK_SHIFT) || Down(VK_MENU)) return false; // quick settings, notifications, cast, project, the menu of Start
        taken = key;
        if (key == VK_X)
        {
            LetGo(); // coming up while the menu of Start opens, it would close it
            return main.TryEnqueue(() => Panels.StartMenu(byKeys: true));
        }
        App.Press(VK_NONAME); // or Windows would open Start when the Windows key comes up
        if (number != null) return main.TryEnqueue(() => number(key == VK_0 ? 9 : key - VK_1));
        return main.TryEnqueue(() => Panels.FromTop(() => Shortcut(key)));
    }

    /// The Windows key and another one, also when the user still holds the first.
    static void Shortcut(VIRTUAL_KEY key)
    {
        if (held != 0) App.Press(key); else App.Press(VK_LWIN, key);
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

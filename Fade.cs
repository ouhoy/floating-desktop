using System.Diagnostics;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;

namespace FloatingDesktop;

/// How everything opens and closes. Windows slides each of its panels and menus in from a side of its own, and out to another one again.
/// Here all of them do the same: they fade in where they belong, with the last few pixels of a movement, and fade out. Only the notifications slide in from the side and out again, as they always did.
/// Windows' own movement still happens, but nobody sees it. This has a thread of its own, because the others wait for Explorer at times.
static unsafe class Fade
{
    static double InTime => Motion.On ? 120 : 1;
    static double OutTime => Motion.On ? 80 : 1;
    static double MoveTime => Motion.On ? 220 : 1;

    /// wait: how long Windows' own movement goes too far to be seen, in ms. From: how far from its place it starts, for those that Windows doesn't move.
    /// Closes: a click inside closes it too, as in a menu. Side: From is to the right of its place, and it slides in all the way instead of fading.
    public readonly record struct Way(double Wait, int From = 0, bool Closes = false, bool Side = false);

    enum Step { Armed, Coming, In, Open, Out }

    sealed class Veil(Step step)
    {
        public Step Step = step;
        public double Since = Now, Before = 1; // when this step began, in ms, and how much of the window there was to see then
        public double Alpha; // for one that slides, how much of the way it has behind it
        public System.Drawing.Point Rest; // where this app's own belong
        public bool Focused; // it has had the focus, so it closes when that goes
        public Way Way;
    }

    static readonly Dictionary<HWND, Veil> veils = [];
    static readonly WINEVENTPROC onEvent = OnEvent; // kept here so that it is not cleaned up while Windows still calls it
    static uint thread;
    static double last, clock;
    static bool moving, watching;

    /// In ms. While something moves, a long wait counts as a short one: Windows was busy and has shown nothing meanwhile, so nothing has moved. Only with veils locked.
    static double Now
    {
        get
        {
            double now = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency, passed = now - last;
            last = now;
            return clock += moving ? Math.Min(passed, 25) : passed;
        }
    }

    public static void Start()
    {
        GiveBack(); // if the app was ended while something faded, that is still open and invisible
        using var ready = new ManualResetEventSlim();
        new Thread(() =>
        {
            PInvoke.PeekMessage(out MSG message, default, 0, 0, 0); // from now on it can get messages
            thread = PInvoke.GetCurrentThreadId();
            Hook(PInvoke.EVENT_SYSTEM_FOREGROUND, PInvoke.EVENT_SYSTEM_FOREGROUND);
            Listen();
            ready.Set();
            while (true)
            {
                while (PInvoke.PeekMessage(out message, default, 0, 0, PEEK_MESSAGE_REMOVE_TYPE.PM_REMOVE))
                    if (message.message == PInvoke.WM_APP) Listen(); else PInvoke.DispatchMessage(message);
                if (Advance()) PInvoke.DwmFlush(); else PInvoke.WaitMessage(); // until the next picture, or until there is something to do
            }
        }) { IsBackground = true, Name = "Fade", Priority = ThreadPriority.Highest }.Start();
        ready.Wait();
    }

    static readonly List<IDisposable> hooks = [];
    static readonly HashSet<uint> heard = []; // programs, and the taskbar's thread

    static void Hook(uint from, uint to, uint process = 0, uint thread = 0) => hooks.Add(PInvoke.SetWinEventHook(from, to, null, onEvent, process, thread, PInvoke.WINEVENT_OUTOFCONTEXT));

    /// Only to who matters: Explorer never throws away the menu of Start, keeps a new one for each time, and reports all of them whenever the taskbar changes sides. Again and again, because any of them can start anew.
    static void Listen()
    {
        foreach (var window in Panels.Known())
            if (heard.Add(Panels.ProcessOf(window)))
            {
                Hook(PInvoke.EVENT_OBJECT_SHOW, PInvoke.EVENT_OBJECT_HIDE, Panels.ProcessOf(window));
                Hook(PInvoke.EVENT_OBJECT_CLOAKED, PInvoke.EVENT_OBJECT_UNCLOAKED, Panels.ProcessOf(window));
            }
        if (ThreadOf(Taskbar.Window) is var taskbar and not 0 && heard.Add(taskbar)) Hook(PInvoke.EVENT_OBJECT_CREATE, PInvoke.EVENT_OBJECT_HIDE, thread: taskbar);
    }

    /// Something of Windows' own is about to open. What is closed now stays invisible until it fades in.
    public static void Arm()
    {
        lock (veils)
        {
            Still(1000);
            foreach (var window in Panels.Known())
                if (!veils.ContainsKey(window) && !Panels.Open(window)) Cover(window, new(Step.Armed));
        }
        PInvoke.PostThreadMessage(thread, PInvoke.WM_APP, default, default);
    }

    /// Fades in a window that has just opened.
    public static void Come(HWND window, Way way)
    {
        lock (veils)
        {
            if (!veils.TryGetValue(window, out var veil)) Cover(window, veil = new(Step.Coming));
            Come(window, veil, way);
        }
        PInvoke.PostThreadMessage(thread, PInvoke.WM_NULL, default, default);
    }

    static void Come(HWND window, Veil veil, Way way) =>
        (veil.Step, veil.Since, veil.Way, veil.Focused) = (Step.Coming, Now, way, veil.Focused || ThreadOf(PInvoke.GetForegroundWindow()) == ThreadOf(window));

    /// Fades out a window that is about to close, and says how long that takes, in ms.
    public static int Go(HWND window)
    {
        lock (veils)
        {
            if (!veils.TryGetValue(window, out var veil)) return 0;
            Go(veil);
        }
        PInvoke.PostThreadMessage(thread, PInvoke.WM_NULL, default, default);
        return (int)OutTime;
    }

    /// A mouse button is about to go down there, or null: a key that closes things. Windows decides within a moment how something closes, so it is too late once it does.
    public static void Press(System.Drawing.Point? place)
    {
        var at = place is { } point ? PInvoke.GetAncestor(PInvoke.WindowFromPoint(point), GET_ANCESTOR_FLAGS.GA_ROOT) : default;
        lock (veils)
        {
            var open = veils.Where(veil => veil.Value.Step is Step.Coming or Step.In or Step.Open).ToList();
            bool inside = open.Any(veil => ThreadOf(veil.Key) == ThreadOf(at) || Panels.Belong(veil.Key, at));
            if (inside ? open.Any(veil => veil.Value.Way.Closes) : open.Count > 0) Still(300);
            pressed = (Environment.TickCount64, Panels.ProcessOf(at) == Environment.ProcessId ? [.. open.Select(veil => veil.Key)] : []);
            if (inside || at.IsNull || Panels.ProcessOf(at) != Environment.ProcessId && Has(at, WINDOW_EX_STYLE.WS_EX_NOACTIVATE)) return; // the keyboard on the screen closes nothing
            foreach (var veil in open) Go(veil.Value);
        }
        PInvoke.PostThreadMessage(thread, PInvoke.WM_NULL, default, default);
    }

    static (long At, HWND[] Open) pressed = (0, []);

    /// What was open when the mouse button went down on a bar, which gets to know of it later: it may have closed by then. Only once for each click.
    public static HWND[] Pressed()
    {
        lock (veils)
        {
            var last = Environment.TickCount64 - pressed.At < 300 ? pressed.Open : [];
            pressed = (0, []);
            return last;
        }
    }

    static void Go(Veil veil) { if (veil.Step != Step.Out) (veil.Step, veil.Since, veil.Before) = (Step.Out, Now, veil.Alpha); }

    /// Everything as Windows had it.
    public static void GiveBack()
    {
        foreach (var window in Panels.Known()) if (IsCovered(window)) Uncover(window);
        Turn(true, true);
    }

    static bool Has(HWND window, WINDOW_EX_STYLE style) => ((WINDOW_EX_STYLE)PInvoke.GetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE)).HasFlag(style);
    static bool IsCovered(HWND window) => Has(window, WINDOW_EX_STYLE.WS_EX_LAYERED);

    static void Cover(HWND window, Veil veil)
    {
        if (!IsCovered(window)) PInvoke.SetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, PInvoke.GetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE) | (int)WINDOW_EX_STYLE.WS_EX_LAYERED);
        Show(window, 0);
        veils[window] = veil;
    }

    /// It has closed. Explorer shows the menu of Start, hides it and shows it again, so that one stays invisible for a while.
    static void Closed(HWND window) { if (Panels.IsMenu(window)) Cover(window, new(Step.Armed)); else Uncover(window); }

    static void Uncover(HWND window)
    {
        veils.Remove(window);
        if (PInvoke.GetWindowRect(window, out RECT now) && Panels.RestOf(window, now)?.X is { } x && x < now.left) // it slid out, and Windows would leave it there: it would open out of the screen
            PInvoke.SetWindowPos(window, default, x, now.top, 0, 0, Panels.Move | SET_WINDOW_POS_FLAGS.SWP_ASYNCWINDOWPOS);
        Show(window, 1);
    }

    static void Show(HWND window, double alpha) => PInvoke.SetLayeredWindowAttributes(window, default, (byte)Math.Round(255 * alpha), LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);

    /// One that slides only fades on its way out, because Windows hides it before it is all the way there.
    static void Show(HWND window, Veil veil, double alpha)
    {
        veil.Alpha = alpha;
        if (veil.Way.Side) Put(window, veil, veil.Way.From * (1 - alpha), 0);
        Show(window, veil.Way.Side && veil.Step == Step.In ? 1 : alpha);
    }

    /// So far from its place, in pixels. Returns whether it was to the right of it before.
    static bool Put(HWND window, Veil veil, double right, double down)
    {
        PInvoke.GetWindowRect(window, out RECT now); // each time: Start can still change its height
        var place = Panels.RestOf(window, now) ?? veil.Rest;
        var (x, y) = (place.X + (int)Math.Round(right), place.Y + (int)Math.Round(down));
        if ((x, y) != (now.left, now.top)) PInvoke.SetWindowPos(window, default, x, y, 0, 0, Panels.Move | SET_WINDOW_POS_FLAGS.SWP_ASYNCWINDOWPOS);
        return now.left > place.X;
    }

    static uint ThreadOf(HWND window) => PInvoke.GetWindowThreadProcessId(window, null);

    // Windows doesn't move its panels while its own switches for animations are off. The one for what is inside of windows is off for the moment in which something opens or closes, the one for windows for as long as something is open.

    static double stillUntil;
    public static bool IsStill => stillUntil != 0;

    /// 0: over.
    static void Still(double ms)
    {
        bool was = IsStill;
        _ = Motion.On; // this remembers what the user wants, before it can't be seen any more
        stillUntil = ms > 0 ? Now + ms : 0;
        if (was != IsStill) Turn(!IsStill, !IsStill && !watching);
    }

    /// Only for now: this isn't saved, and no program is told. On is what the user has chosen, which stays saved.
    static void Turn(bool insideOn, bool windowsOn)
    {
        const string desktop = @"HKEY_CURRENT_USER\Control Panel\Desktop";
        bool inside = insideOn && (Microsoft.Win32.Registry.GetValue(desktop, "UserPreferencesMask", null) is not byte[] { Length: > 4 } saved || (saved[4] & 2) != 0);
        var windows = new ANIMATIONINFO { cbSize = (uint)sizeof(ANIMATIONINFO), iMinAnimate = windowsOn && Microsoft.Win32.Registry.GetValue(desktop + @"\WindowMetrics", "MinAnimate", null) as string != "0" ? 1 : 0 };
        PInvoke.SystemParametersInfo(SYSTEM_PARAMETERS_INFO_ACTION.SPI_SETCLIENTAREAANIMATION, 0, (void*)(inside ? 1 : 0), 0);
        PInvoke.SystemParametersInfo(SYSTEM_PARAMETERS_INFO_ACTION.SPI_SETANIMATION, windows.cbSize, &windows, 0);
    }

    static void OnEvent(HWINEVENTHOOK hook, uint what, HWND window, int part, int child, uint thread, uint time)
    {
        if (part != 0 || child != 0 || window.IsNull) return;
        lock (veils)
        {
            if (what == PInvoke.EVENT_SYSTEM_FOREGROUND)
                foreach (var (open, veil) in veils)
                {
                    if (ThreadOf(open) == ThreadOf(window) || Panels.Belong(open, window)) veil.Focused = true;
                    else if (veil.Focused && veil.Step is Step.Coming or Step.In or Step.Open) // and that closes it
                    {
                        Still(300);
                        Go(veil);
                    }
                }
            else if (what is PInvoke.EVENT_OBJECT_HIDE or PInvoke.EVENT_OBJECT_CLOAKED) { if (veils.ContainsKey(window)) Closed(window); }
            else if (!veils.ContainsKey(window) && (Panels.IsMenu(window) || what != PInvoke.EVENT_OBJECT_CREATE && Panels.WayOf(window) != null)) Cover(window, new(Step.Armed)); // made just now, or not opened by this app
        }
    }

    /// The next picture. False when nothing moves any more.
    static bool Advance()
    {
        lock (veils)
        {
            double now = Now;
            if (IsStill && now > stillUntil) Still(0);
            foreach (var (window, veil) in veils.ToList())
            {
                if (veil.Step != Step.Armed && !Panels.Open(window)) { Closed(window); continue; }
                double time = now - veil.Since;
                if (veil.Step == Step.Armed)
                {
                    if (Panels.Open(window) && Panels.HasSize(window))
                    {
                        if (IsStill) Still(100);
                        if (Panels.WayOf(window) is { } way) Come(window, veil, way); else Uncover(window);
                    }
                    else if (time > 2000) Uncover(window);
                }
                else if (veil.Step == Step.Coming && time >= veil.Way.Wait && (!veil.Way.Side || Put(window, veil, veil.Way.From, 0) || time > 500)) // invisible until it is at the side: it only moves when its program gets to it
                {
                    PInvoke.GetWindowRect(window, out RECT place);
                    (veil.Step, veil.Since, veil.Rest, time) = (Step.In, now, new(place.left, place.top), 0);
                }
                else if (veil.Step == Step.Out)
                {
                    if (time > (ThreadOf(PInvoke.GetForegroundWindow()) == ThreadOf(window) ? 400 : 2000)) { veil.Focused = false; Come(window, veil, veil.Way with { Wait = 0, From = veil.Way.Side ? veil.Way.From : 0 }); } // it hasn't closed after all
                    else if (veil.Alpha > 0) Show(window, veil, Math.Max(0, veil.Before * (1 - time / OutTime)));
                }
                if (veil.Step != Step.In) continue;
                double left = Math.Pow(1 - Math.Min(1, time / MoveTime), 3); // of the movement
                if (veil.Way.From != 0 && !veil.Way.Side) Put(window, veil, 0, veil.Way.From * left);
                Show(window, veil, veil.Way.Side ? 1 - left : Math.Min(1, time / InTime));
                if (time > MoveTime) veil.Step = Step.Open;
            }
            if (watching != (watching = veils.Values.Any(veil => veil.Step != Step.Armed)))
            {
                Keys.Watch(watching);
                Turn(!IsStill, !IsStill && !watching);
            }
            return moving = IsStill || veils.Values.Any(veil => veil.Step != Step.Open);
        }
    }

    /// It is on its way to its place, so nothing else should put it there.
    public static bool Moves(HWND window) { lock (veils) return veils.TryGetValue(window, out var veil) && veil.Step == Step.In && veil.Way.From != 0; }
}

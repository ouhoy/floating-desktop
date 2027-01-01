using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;
using WinRT;

namespace FloatingDesktop;

/// A borderless window that shows the desktop behind it, never takes the focus and stays out of Alt+Tab.
abstract unsafe class Overlay : Window
{
    public readonly HWND Handle;
    readonly SUBCLASSPROC onMessage;

    /// These windows leave the focus with the app the user is in, though WinUI's buttons try to take it on every click. Only a menu of our own needs it,
    /// and a panel or a menu of another program, because those close when they lose the focus.
    public static bool MayTakeFocus
    {
        get => mayTakeFocus;
        set
        {
            if (value == mayTakeFocus) return;
            mayTakeFocus = value;
            foreach (var window in all) window.Activate(value);
        }
    }
    static bool mayTakeFocus;
    static readonly List<Overlay> all = [];

    void Activate(bool may)
    {
        var style = (WINDOW_EX_STYLE)PInvoke.GetWindowLong(Handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE) & ~WINDOW_EX_STYLE.WS_EX_NOACTIVATE;
        PInvoke.SetWindowLong(Handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (int)(may ? style : style | WINDOW_EX_STYLE.WS_EX_NOACTIVATE));
    }

    static readonly HOOKPROC filter = (code, w, l) =>
        !mayTakeFocus && (uint)code is PInvoke.HCBT_ACTIVATE or PInvoke.HCBT_SETFOCUS && PInvoke.GetWindowThreadProcessId(new HWND((nint)w.Value), null) == PInvoke.GetCurrentThreadId() ? new LRESULT(1) : PInvoke.CallNextHookEx(default, code, w, l);
    static SafeHandle? filtering;

    /// The middle of something in the window, in pixels from the left edge of the screen.
    protected int CentreOf(FrameworkElement part) => AppWindow.Position.X + (int)Math.Round(part.TransformToVisual(null).TransformPoint(new(part.ActualWidth / 2, 0)).X * Scale);

    protected RECT PlaceOf(FrameworkElement part)
    {
        var all = part.TransformToVisual(null).TransformBounds(new(0, 0, part.ActualWidth, part.ActualHeight));
        int X(double x) => AppWindow.Position.X + (int)Math.Round(x * Scale);
        int Y(double y) => AppWindow.Position.Y + (int)Math.Round(y * Scale);
        return new(X(all.Left), Y(all.Top), X(all.Right), Y(all.Bottom));
    }

    public double Scale => PInvoke.GetDpiForWindow(Handle) / 96.0;
    protected static int ScreenWidth => PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN);
    protected static int ScreenHeight => PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSCREEN);

    protected Overlay(string title)
    {
        filtering ??= PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_CBT, filter, null, PInvoke.GetCurrentThreadId());
        Title = title;
        SystemBackdrop = new ClearBackdrop();
        Handle = new((void*)WinRT.Interop.WindowNative.GetWindowHandle(this));
        var look = OverlappedPresenter.Create();
        look.SetBorderAndTitleBar(false, false);
        look.IsResizable = look.IsMaximizable = look.IsMinimizable = false;
        look.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(look);
        AppWindow.IsShownInSwitchers = false;

        PInvoke.SetWindowLong(Handle, WINDOW_LONG_PTR_INDEX.GWL_STYLE, unchecked((int)WINDOW_STYLE.WS_POPUP)); // no frame at all
        var style = (WINDOW_EX_STYLE)PInvoke.GetWindowLong(Handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        PInvoke.SetWindowLong(Handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (int)(style | WINDOW_EX_STYLE.WS_EX_NOACTIVATE | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW));
        Set(DWMWINDOWATTRIBUTE.DWMWA_WINDOW_CORNER_PREFERENCE, 1); // square, or Windows would round and outline the invisible window
        Set(DWMWINDOWATTRIBUTE.DWMWA_BORDER_COLOR, 0xFFFFFFFE); // none
        BlackIsClear(Handle);

        all.Add(this);

        onMessage = (window, message, w, l, _, _) => OnMessage(message, w, l) is { } answer ? new LRESULT(answer) : PInvoke.DefSubclassProc(window, message, w, l);
        PInvoke.SetWindowSubclass(Handle, onMessage, 1, 0);
        PInvoke.SetWindowPos(Handle, default, 0, 0, 0, 0, SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED | SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
    }

    protected static void BlackIsClear(HWND window)
    {
        var empty = PInvoke.CreateRectRgn(-2, -2, -1, -1);
        PInvoke.DwmEnableBlurBehindWindow(window, new DWM_BLURBEHIND { dwFlags = 3, fEnable = true, hRgnBlur = empty });
        PInvoke.DeleteObject(empty);
    }

    void Set(DWMWINDOWATTRIBUTE what, uint value) => PInvoke.DwmSetWindowAttribute(Handle, what, &value, 4);

    protected virtual nint? OnMessage(uint message, WPARAM w, LPARAM l)
    {
        if (message == PInvoke.WM_NCCALCSIZE) return 0; // the window has no frame, only content
        if (message != PInvoke.WM_ERASEBKGND) return null;
        PInvoke.GetClientRect(Handle, out RECT all);
        PInvoke.FillRect(new HDC((void*)w.Value), &all, new HBRUSH(PInvoke.GetStockObject(GET_STOCK_OBJECT_FLAGS.BLACK_BRUSH).Value));
        return 1;
    }
}

/// A strip along the top or bottom of the screen that other windows keep clear of. Or it hides until the mouse comes to that edge, and leaves the screen to them.
abstract class Bar : Overlay
{
    static readonly uint Changed = PInvoke.RegisterWindowMessage("FloatingDesktopBar"), TaskbarCreated = PInvoke.RegisterWindowMessage("TaskbarCreated");

    readonly uint edge;
    readonly uint firstDpi;
    readonly double room;
    double thickness;
    RECT place;
    bool placing;

    /// room: how high the window is, if that is more than what other windows keep clear of.
    protected Bar(string title, uint edge, double thickness, double room = 0) : base(title)
    {
        (this.edge, this.thickness, this.room, firstDpi) = (edge, thickness, Math.Max(room, thickness), PInvoke.GetDpiForWindow(Taskbar.Window));
        Reserve();
        watch = DispatcherQueue.CreateTimer();
        watch.Interval = TimeSpan.FromMilliseconds(60);
        watch.Tick += (_, _) => Watch();
    }

    unsafe APPBARDATA Data() => new() { cbSize = (uint)sizeof(APPBARDATA), hWnd = Handle, uCallbackMessage = Changed, uEdge = edge };

    void Reserve()
    {
        var data = Data();
        PInvoke.SHAppBarMessage(PInvoke.ABM_NEW, ref data);
        place = default;
        Place();
    }

    public void Release()
    {
        var data = Data();
        PInvoke.SHAppBarMessage(PInvoke.ABM_REMOVE, ref data);
    }

    /// Windows announces every move of the taskbar many times over, also while a panel is sliding open.
    void PlaceSoon()
    {
        if (!placing) placing = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Place);
    }

    protected void Place()
    {
        placing = false;
        int size = (int)Math.Round(room * Scale), kept = hides ? 0 : (int)Math.Round(thickness * Scale);
        var data = Data();
        RECT Strip(int height) => edge == PInvoke.ABE_TOP ? new RECT(0, 0, ScreenWidth, height) : new RECT(0, ScreenHeight - height, ScreenWidth, ScreenHeight);
        var keep = data.rc = Strip(kept);
        PInvoke.SHAppBarMessage(PInvoke.ABM_QUERYPOS, ref data); // the invisible taskbar already keeps part of the bottom clear
        if (edge == PInvoke.ABE_TOP) data.rc = keep; else data.rc.top = Math.Min(keep.top, data.rc.bottom); // at the top it is only there for a moment
        if (!data.rc.Equals(place))
        {
            place = data.rc;
            PInvoke.SHAppBarMessage(PInvoke.ABM_SETPOS, ref data);
        }
        var want = Strip(size);
        AppWindow.MoveAndResize(new(want.left, want.top, want.Width, want.Height));
        OnPlaced(want);
    }

    protected virtual void OnPlaced(RECT where) { }

    protected void Resize(double thickness)
    {
        if (this.thickness == thickness) return;
        this.thickness = thickness;
        Place();
    }

    // Hiding.

    readonly DispatcherQueueTimer watch;
    bool hides, onlyForWindows;
    int waited; // how often in a row the mouse was where the bar should change
    /// It is out of the screen now.
    protected bool Away { get; private set; }

    /// Whether it leaves the screen to the windows, always or only when one of them needs the place.
    protected void SetHiding(bool on, bool onlyForWindows = false)
    {
        this.onlyForWindows = onlyForWindows;
        if (hides != on)
        {
            hides = on;
            Place();
        }
        if (on) watch.Start(); else { watch.Stop(); if (Away) Come(); }
    }

    /// Something of it is in use, so it must stay.
    protected virtual bool Busy => Shown != null;
    /// Where it is when it isn't away, in pixels.
    protected abstract RECT Body { get; }

    void Watch()
    {
        if (!AppWindow.IsVisible) return; // an app fills the screen
        PInvoke.GetCursorPos(out var mouse);
        var body = Body;
        bool there = mouse.X >= body.left && mouse.X < body.right && (edge == PInvoke.ABE_TOP ? mouse.Y < body.bottom : mouse.Y >= body.top);
        bool touches = edge == PInvoke.ABE_TOP ? mouse.Y <= 0 : mouse.Y >= ScreenHeight - 1;
        bool wanted = Busy || (Away ? touches : there) || onlyForWindows && !InTheWay(body);
        if (wanted != Away) { waited = 0; return; }
        if (++waited < (wanted ? 2 : 6) && !Busy) return; // not when the mouse only passes by
        waited = 0;
        if (Away) Come(); else Go();
    }

    static bool InTheWay(RECT body)
    {
        var front = PInvoke.GetForegroundWindow();
        return Apps.HasButton(front) && !PInvoke.IsIconic(front) && PInvoke.GetWindowRect(front, out RECT window)
            && window.left < body.right && window.right > body.left && window.top < body.bottom && window.bottom > body.top;
    }

    protected void Come()
    {
        Away = false;
        OnAway(false);
        Slide(250, (Motion.Stop, 0, Out), (Motion.Stop, 1, 0));
    }

    async void Go()
    {
        Away = true;
        Slide(200, (Motion.Fall, 1, Out));
        await Task.Delay(Motion.Time(200));
        if (Away) OnAway(true);
    }

    /// Clicks go to the window behind while it is away.
    protected abstract void OnAway(bool away);

    float Out => (float)(edge == PInvoke.ABE_TOP ? -thickness : thickness);

    /// The whole bar moves in from the edge of the screen, or out.
    void Slide(double ms, params ((System.Numerics.Vector2, System.Numerics.Vector2) Curve, float At, float Y)[] stops)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(Content, true);
        Motion.Jump(ElementCompositionPreview.GetElementVisual(Content), ms, 0, stops);
    }

    // Menus of its own.

    /// The one that is open, and what it belongs to.
    protected static FlyoutBase? Shown { get; private set; }
    static FrameworkElement? shownFor;
    static HWND shownIn; // its window
    public static bool HasMenu => Shown != null;

    /// Whatever is open closes when the mouse goes down on the bar.
    protected static void Pressable(FrameworkElement root)
    {
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) =>
        {
            Panels.Dismiss(Shown == null ? null : shownFor);
            Shown?.Hide();
        }), true);
        foreach (var let in new[] { UIElement.PointerReleasedEvent, UIElement.PointerCanceledEvent, UIElement.PointerCaptureLostEvent })
            root.AddHandler(let, new PointerEventHandler((_, _) => root.DispatcherQueue.TryEnqueue(() => { if (Shown == null) Panels.Settle(); })), true); // after what the click opens
    }

    protected static MenuFlyoutItem Item(string text, string symbol, Action click)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = symbol } };
        item.Click += (_, _) => click();
        return item;
    }

    protected static void Open(string address) => _ = Windows.System.Launcher.LaunchUriAsync(new Uri(address));

    /// When the menu is closed and the user's window has the focus again.
    protected void After(FlyoutBase menu, Action act) => menu.Closed += (_, _) => DispatcherQueue.TryEnqueue(() => act());

    /// Where it is, or at a point in it.
    protected void Show(FlyoutBase what, FrameworkElement on, Windows.Foundation.Point? at = null)
    {
        var theme = App.Light ? ElementTheme.Light : ElementTheme.Dark; // what it opens from can have other colours, because of the wallpaper
        Style Look(Type kind) => new(kind) { BasedOn = (Style)App.Current.Resources[$"Default{kind.Name}Style"], Setters = { new Setter(FrameworkElement.RequestedThemeProperty, theme), new Setter(FrameworkElement.MarginProperty, new Thickness(0, at == null ? 3 : 0, 0, 0)) } }; // with WinUI's own distance that makes 8, as for Windows' panels
        if (what is MenuFlyout menu) menu.MenuFlyoutPresenterStyle = Look(typeof(MenuFlyoutPresenter));
        else if (what is Flyout panel)
        {
            (panel.FlyoutPresenterStyle, panel.SystemBackdrop) = (Look(typeof(FlyoutPresenter)), new Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop());
            panel.FlyoutPresenterStyle.Setters.Add(new Setter(Control.BackgroundProperty, new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent)));
            panel.FlyoutPresenterStyle.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 1000));
        }
        what.ShouldConstrainToRootBounds = false;
        what.Placement = edge == PInvoke.ABE_BOTTOM ? FlyoutPlacementMode.Top : what is Flyout ? FlyoutPlacementMode.Bottom : FlyoutPlacementMode.BottomEdgeAlignedLeft;
        what.OverlayInputPassThroughElement = Content;
        what.AreOpenCloseAnimationsEnabled = false; // it fades like Windows' own panels
        var user = PInvoke.GetForegroundWindow();
        what.Opened += (_, _) => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => // WinUI only puts it in its place after this
        {
            if (Shown == what && !shownIn.IsNull) Fade.Come(shownIn, new(0, (int)((edge == PInvoke.ABE_TOP ? -8 : 8) * Scale)));
        });
        bool gone = false;
        what.Closing += async (_, e) =>
        {
            if (gone || Shown != what) return;
            gone = true;
            int ms = Fade.Go(shownIn);
            if (ms == 0) return;
            e.Cancel = true;
            await Task.Delay(ms);
            what.Hide();
        };
        what.Closed += (_, _) =>
        {
            if (Shown != what) return; // another one is open already
            (Shown, MayTakeFocus) = (null, false);
            if (Panels.ProcessOf(PInvoke.GetForegroundWindow()) == Environment.ProcessId) Panels.Focus(user); // unless the user clicked on another window
        };
        if (Shown is { } last) { Shown = null; last.Hide(); } // it is still fading out
        (Shown, shownFor, MayTakeFocus) = (what, on, true);
        Panels.Focus(Handle); // Windows only closes a menu on an outside click if its owner is in front
        var before = Popups();
        what.ShowAt(on, new FlyoutShowOptions { Position = at });
        shownIn = Popups().Except(before).FirstOrDefault();
        if (!shownIn.IsNull) Fade.Come(shownIn, new(double.PositiveInfinity)); // not before it is in its place
    }

    /// The windows that WinUI makes for menus.
    static List<HWND> Popups()
    {
        var all = new List<HWND>();
        for (HWND window = default; !(window = PInvoke.FindWindowEx(default, window, "Microsoft.UI.Content.PopupWindowSiteBridge", null)).IsNull;)
            if (Panels.ProcessOf(window) == Environment.ProcessId && Panels.Open(window)) all.Add(window);
        return all;
    }

    /// A right-click on an empty part.
    protected void Menu(FrameworkElement on, Windows.Foundation.Point at)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(Item("Task Manager", "\uE9D9", () => App.Press(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_SHIFT, VIRTUAL_KEY.VK_ESCAPE)));
        menu.Items.Add(Item("Show desktop", "\uE7F4", () => After(menu, () => App.Press(VIRTUAL_KEY.VK_LWIN, VIRTUAL_KEY.VK_D))));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Dock and top bar settings", "\uE713", () => After(menu, App.Current.OpenSettings)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Quit and bring back the taskbar", "\uE7E8", () => App.Current.Quit()));
        Show(menu, on, new(at.X, edge == PInvoke.ABE_TOP ? on.ActualHeight : Math.Min(at.Y, 8)));
    }

    /// The user chose another display scale and this window still has the old one. Windows is late to tell windows about it or doesn't at all, but the taskbar always has the new scale at once.
    public bool HasOldScale => PInvoke.GetDpiForWindow(Taskbar.Window) is var now && now != 0 && now != firstDpi && now != PInvoke.GetDpiForWindow(Handle);

    /// An app fills the whole screen, a film or a game.
    protected virtual void OnFullScreen(bool on) { if (on) AppWindow.Hide(); else AppWindow.Show(false); }

    protected override nint? OnMessage(uint message, WPARAM w, LPARAM l)
    {
        if (message == Changed && w.Value == PInvoke.ABN_POSCHANGED) PlaceSoon();
        else if (message == Changed && w.Value == PInvoke.ABN_FULLSCREENAPP) OnFullScreen(l.Value != 0);
        else if (message == TaskbarCreated) { Taskbar.Hide(); Reserve(); App.Current.Refresh(); } // Explorer restarted
        else if (message is PInvoke.WM_DISPLAYCHANGE or PInvoke.WM_DPICHANGED) PlaceSoon();
        else if (message == PInvoke.WM_SETTINGCHANGE) App.Current.OnSettings();
        else if (message == PInvoke.WM_ENDSESSION && w.Value != 0) Taskbar.GiveBack(); // the user signs out
        else if (message == PInvoke.WM_SYSCOMMAND && (w.Value & 0xFFF0) == PInvoke.SC_CLOSE) { Shown?.Hide(); return 0; } // Alt+F4 with a menu open is only for the menu
        else if (message == PInvoke.WM_CLOSE) App.Current.Quit(); // another program, such as Task Manager, asks the app to end
        return base.OnMessage(message, w, l);
    }
}

/// Lets the desktop show through the whole window.
partial class ClearBackdrop : SystemBackdrop
{
    static Windows.UI.Composition.Compositor? compositor;
    static nint queue;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        base.OnTargetConnected(target, root);
        if (compositor == null)
        {
            if (Windows.System.DispatcherQueue.GetForCurrentThread() == null) CreateDispatcherQueueController(new() { Size = 12, Thread = 2, Apartment = 0 }, out queue);
            compositor = new();
        }
        target.SystemBackdrop = compositor.CreateColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        base.OnTargetDisconnected(target);
        target.SystemBackdrop = null;
    }

    /// The built-in answer to a change of theme fails for a material of one's own.
    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot root) { }

    struct Options { public int Size, Thread, Apartment; }
    [DllImport("CoreMessaging.dll")] static extern int CreateDispatcherQueueController(Options options, out nint controller);
}

/// The taskbar's material. The ready-made one turns flat grey in windows without the focus, which these always are.
partial class TaskbarAcrylic : SystemBackdrop
{
    readonly DesktopAcrylicController controller = new() { Kind = DesktopAcrylicKind.Base };
    readonly SystemBackdropConfiguration state = new() { IsInputActive = true };

    public bool Light { set => state.Theme = value ? SystemBackdropTheme.Light : SystemBackdropTheme.Dark; }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        base.OnTargetConnected(target, root);
        controller.SetSystemBackdropConfiguration(state);
        controller.AddSystemBackdropTarget(target);
        Smooth(target);
    }

    /// WinUI cuts round corners out of a material pixel by pixel, without smoothing, and has the switch for that, IContentExternalBackdropLink.ExternalBackdropBorderMode, but doesn't show it to apps yet.
    static unsafe void Smooth(object target)
    {
        if (target is not IWinRTObject known || known.NativeObject.TryAs<WinRT.Interop.IUnknownVftbl>(new Guid("1054bf83-b35b-5fde-8dd7-ac3bb3e6ce27"), out var link) != 0) return;
        using (link) ((delegate* unmanaged[Stdcall]<nint, int, int>)(*(void***)link.ThisPtr)[8])(link.ThisPtr, (int)CompositionBorderMode.Soft);
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        base.OnTargetDisconnected(target);
        controller.RemoveSystemBackdropTarget(target);
    }

    /// The built-in answer to a change of theme fails for a material of one's own.
    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot root) { }
}

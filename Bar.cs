using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace FloatingDesktop;

/// A borderless window that shows the desktop behind it, never takes the focus and stays out of Alt+Tab.
abstract unsafe class Overlay : Window
{
    public readonly HWND Handle;
    readonly SUBCLASSPROC onMessage;

    /// Like the taskbar, these windows must leave the focus with the app the user is in, and WinUI's buttons take it on every click. Only a menu of our own needs it.
    public static bool MayTakeFocus;
    static readonly HOOKPROC filter = (code, w, l) =>
        !MayTakeFocus && (uint)code is PInvoke.HCBT_ACTIVATE or PInvoke.HCBT_SETFOCUS && PInvoke.GetWindowThreadProcessId(new HWND((nint)w.Value), null) == PInvoke.GetCurrentThreadId() ? new LRESULT(1) : PInvoke.CallNextHookEx(default, code, w, l);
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

/// A strip along the top or bottom of the screen that other windows keep clear of.
abstract unsafe class Bar : Overlay
{
    static readonly uint Changed = PInvoke.RegisterWindowMessage("FloatingDesktopBar"), TaskbarCreated = PInvoke.RegisterWindowMessage("TaskbarCreated");

    readonly uint edge;
    readonly double thickness;
    readonly uint firstDpi;
    RECT place;
    bool placing;

    protected Bar(string title, uint edge, double thickness) : base(title)
    {
        (this.edge, this.thickness, firstDpi) = (edge, thickness, PInvoke.GetDpiForWindow(Taskbar.Window));
        Reserve();
    }

    APPBARDATA Data() => new() { cbSize = (uint)sizeof(APPBARDATA), hWnd = Handle, uCallbackMessage = Changed, uEdge = edge };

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

    void Place()
    {
        placing = false;
        int size = (int)Math.Round(thickness * Scale);
        var data = Data();
        var want = edge == PInvoke.ABE_TOP ? new RECT(0, 0, ScreenWidth, size) : new RECT(0, ScreenHeight - size, ScreenWidth, ScreenHeight);
        data.rc = want;
        PInvoke.SHAppBarMessage(PInvoke.ABM_QUERYPOS, ref data); // the invisible taskbar already keeps part of the bottom clear
        if (edge == PInvoke.ABE_TOP) data.rc.bottom = want.bottom; else data.rc.top = Math.Min(want.top, data.rc.bottom);
        if (!data.rc.Equals(place))
        {
            place = data.rc;
            PInvoke.SHAppBarMessage(PInvoke.ABM_SETPOS, ref data);
        }
        AppWindow.MoveAndResize(new(want.left, want.top, want.Width, want.Height));
        OnPlaced(want);
    }

    protected virtual void OnPlaced(RECT where) { }

    /// A right-click on an empty part.
    protected void Menu(FrameworkElement on, Windows.Foundation.Point at)
    {
        MenuFlyoutItem Item(string text, string symbol, Action click)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = symbol } };
            item.Click += (_, _) => click();
            return item;
        }
        var menu = new MenuFlyout { Placement = edge == PInvoke.ABE_TOP ? FlyoutPlacementMode.Bottom : FlyoutPlacementMode.Top };
        menu.Items.Add(Item("Task Manager", "\uE9D9", () => App.Press(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_SHIFT, VIRTUAL_KEY.VK_ESCAPE)));
        menu.Items.Add(Item("Taskbar settings", "\uE713", () => _ = Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:taskbar"))));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Quit and bring back the taskbar", "\uE7E8", () => App.Current.Quit()));
        var user = PInvoke.GetForegroundWindow();
        menu.Closed += (_, _) => { PInvoke.SetForegroundWindow(user); MayTakeFocus = false; };
        MayTakeFocus = true;
        PInvoke.SetForegroundWindow(Handle); // Windows only closes a menu on an outside click if its owner is in front
        menu.ShowAt(on, new FlyoutShowOptions { Position = new(at.X, edge == PInvoke.ABE_TOP ? on.ActualHeight : Math.Min(at.Y, 8)) });
    }

    /// The user chose another display scale and this window still has the old one. Windows is late to tell windows about it or doesn't at all, but the taskbar always has the new scale at once.
    public bool HasOldScale => PInvoke.GetDpiForWindow(Taskbar.Window) is var now && now != 0 && now != firstDpi && now != PInvoke.GetDpiForWindow(Handle);

    protected override nint? OnMessage(uint message, WPARAM w, LPARAM l)
    {
        if (message == Changed && w.Value == PInvoke.ABN_POSCHANGED) PlaceSoon();
        else if (message == Changed && w.Value == PInvoke.ABN_FULLSCREENAPP) { if (l.Value != 0) AppWindow.Hide(); else AppWindow.Show(false); }
        else if (message == TaskbarCreated) { Taskbar.Hide(); Reserve(); App.Current.Refresh(); } // Explorer restarted
        else if (message is PInvoke.WM_DISPLAYCHANGE or PInvoke.WM_DPICHANGED) PlaceSoon();
        else if (message == PInvoke.WM_SETTINGCHANGE) App.Current.OnSettings();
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
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        base.OnTargetDisconnected(target);
        controller.RemoveSystemBackdropTarget(target);
    }

    /// The built-in answer to a change of theme fails for a material of one's own.
    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot root) { }
}

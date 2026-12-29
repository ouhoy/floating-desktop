using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

/// A see-through strip along the top or bottom of the screen that other windows keep clear of.
abstract class Bar : Window
{
    static readonly int Changed = Native.RegisterWindowMessage("FloatingDesktopBar");
    static readonly int TaskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");

    readonly int edge; // 1 = top, 3 = bottom
    readonly double thickness;
    Native.RECT place;
    protected IntPtr Handle;

    protected double PixelScale { get { return PresentationSource.FromVisual(this).CompositionTarget.TransformToDevice.M11; } }

    protected Bar(string title, int edge, double thickness)
    {
        this.edge = edge;
        this.thickness = thickness;
        Title = title;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)); // invisible, but still takes clicks
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        UseLayoutRounding = true;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 14;
        ContextMenu = new ContextMenu();
        // Windows only closes a menu on an outside click if its owner is in front.
        ContextMenuOpening += delegate { Native.SetForegroundWindow(Handle); };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source = (HwndSource)PresentationSource.FromVisual(this);
        Handle = source.Handle;
        // Never take the focus, and stay out of Alt+Tab.
        Native.SetWindowLong(Handle, -20, Native.GetWindowLong(Handle, -20) | 0x08000000 | 0x80);
        source.AddHook(OnMessage);
        Reserve();
    }

    protected override void OnClosed(EventArgs e)
    {
        var data = Data();
        Native.SHAppBarMessage(1, ref data);
        base.OnClosed(e);
    }

    Native.APPBARDATA Data()
    {
        return new Native.APPBARDATA { Size = Marshal.SizeOf(typeof(Native.APPBARDATA)), Window = Handle, Callback = Changed, Edge = edge };
    }

    void Reserve()
    {
        var data = Data();
        Native.SHAppBarMessage(0, ref data);
        place = new Native.RECT();
        Place();
    }

    void Place()
    {
        int size = (int)Math.Round(thickness * PixelScale);
        var data = Data();
        data.Rect = new Native.RECT { Right = Native.GetSystemMetrics(0), Bottom = Native.GetSystemMetrics(1) };
        if (edge == 1) data.Rect.Bottom = size; else data.Rect.Top = data.Rect.Bottom - size;
        if (data.Rect.Equals(place)) return;
        place = data.Rect;
        Native.SHAppBarMessage(3, ref data);
        Left = place.Left / PixelScale;
        Top = place.Top / PixelScale;
        Width = (place.Right - place.Left) / PixelScale;
        Height = size / PixelScale;
    }

    IntPtr OnMessage(IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message == Changed && (int)w == 1) Place();
        else if (message == Changed && (int)w == 2) // a full-screen app opened or closed
        {
            if (l != IntPtr.Zero) Hide(); else { Show(); OnReturn(); }
        }
        else if (message == TaskbarCreated) { Taskbar.Hide(); Reserve(); } // Explorer restarted
        else if (message == 0x7E) Place(); // the screen size changed
        return IntPtr.Zero;
    }

    protected virtual void OnReturn() { }
}

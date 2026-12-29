using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

class Dock : Bar
{
    const double Gap = 12, Size = 68, IconSize = 36;

    // One app per line, by app id or program path. Changed from the right-click menu.
    static readonly string PinFile = System.IO.Path.Combine(Program.Folder, "pins.txt");
    static readonly string[] FirstPins =
    {
        "MSEdge", "Microsoft.Windows.Explorer", "Microsoft.WindowsStore_8wekyb3d8bbwe!App",
        "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
    };

    readonly StackPanel icons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    readonly Dictionary<string, ImageSource> pictures = new Dictionary<string, ImageSource>();
    readonly DispatcherTimer soon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
    readonly Native.EventProc onEvent; // kept here so that it is not cleaned up while Windows still calls it
    readonly IntPtr[] hooks;
    readonly List<string> pins;
    List<string> order = new List<string>();
    string drawn;
    bool menuOpen;

    public Dock() : base("Dock", 3, Size + Gap + 8)
    {
        Content = new Border
        {
            Margin = new Thickness(Gap, 8, Gap, Gap),
            CornerRadius = new CornerRadius(12),
            Background = new LinearGradientBrush(Color.FromArgb(0xF0, 0xF7, 0xFA, 0xFE), Color.FromArgb(0xF0, 0xE8, 0xED, 0xF6), 0),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = icons,
        };
        ContextMenu.Items.Add(Program.QuitItem());

        pins = (File.Exists(PinFile) ? File.ReadAllLines(PinFile) : FirstPins).Where(line => line.Trim() != "").ToList();
        soon.Tick += delegate { soon.Stop(); Refresh(); };
        onEvent = OnEvent;
        hooks = new[]
        {
            Native.SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, onEvent, 0, 0, 0), // another window came to the front
            Native.SetWinEventHook(0x8000, 0x8003, IntPtr.Zero, onEvent, 0, 0, 0), // created, destroyed, shown, hidden
            Native.SetWinEventHook(0x8017, 0x8018, IntPtr.Zero, onEvent, 0, 0, 0), // hidden or shown by Windows itself
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Refresh();
    }

    protected override void OnClosed(EventArgs e)
    {
        // Stop listening first, or the returning taskbar gets hidden again.
        foreach (var hook in hooks) Native.UnhookWinEvent(hook);
        soon.Stop();
        base.OnClosed(e);
    }

    void OnEvent(IntPtr hook, uint evt, IntPtr window, int obj, int child, uint thread, uint time)
    {
        if (obj != 0 || window == IntPtr.Zero) return;
        if (evt == 0x8002 && window == Taskbar.Window) Native.ShowWindow(window, 0); // Windows shows the taskbar again now and then
        else soon.Start();
    }

    void Refresh()
    {
        if (menuOpen) return; // redrawing would leave the menu without its icon; it refreshes on closing
        var windows = new Dictionary<string, List<IntPtr>>();
        foreach (var window in Native.AppWindows())
        {
            string id = Native.AppId(window);
            if (id == null) continue;
            if (!windows.ContainsKey(id)) windows[id] = new List<IntPtr>();
            windows[id].Add(window);
        }
        // Pinned apps first, then the rest in the order they were opened.
        order = pins.Concat(order.Where(windows.ContainsKey)).Concat(windows.Keys).Distinct().ToList();

        IntPtr front = Native.GetForegroundWindow();
        string state = string.Join("|", order.Select(id => id + (windows.ContainsKey(id) ? windows[id].Contains(front) ? "**" : "*" : "")));
        if (state == drawn) return;
        if (IsMouseOver && Mouse.LeftButton == MouseButtonState.Pressed) { soon.Start(); return; } // redrawing now would lose the click
        drawn = state;

        icons.Children.Clear();
        icons.Children.Add(Holder(Program.Button("Start", StartPicture(), Hover, PlacementMode.Top, () => Native.PressWindows(0))));
        icons.Children.Add(Holder(Program.Button("Task view", TaskViewPicture(), Hover, PlacementMode.Top, () => Native.PressWindows(0x09))));
        // ponytail: with more apps than fit, the last ones run off the edge; add scrolling if that happens in real use.
        foreach (string id in order) icons.Children.Add(AppButton(id, windows.ContainsKey(id) ? windows[id] : new List<IntPtr>(), front));
    }

    const string Hover = "#18000000";

    static FrameworkElement Holder(Button button)
    {
        button.Width = button.Height = 56;
        return new Grid { Width = 68, Children = { button } };
    }

    FrameworkElement AppButton(string id, List<IntPtr> open, IntPtr front)
    {
        ImageSource picture;
        if (!pictures.TryGetValue(id, out picture)) pictures[id] = picture = Native.Icon(id, (int)Math.Round(IconSize * PixelScale));
        var image = new Image { Source = picture, Width = IconSize, Height = IconSize };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        string name = AppName(id);
        var button = Program.Button(name, image, Hover, PlacementMode.Top, () => Click(id, open));
        var menu = button.ContextMenu = new ContextMenu();
        menu.Opened += delegate { menuOpen = true; };
        button.ToolTipOpening += (sender, e) => e.Handled = menuOpen; // the name would cover the menu
        menu.Closed += delegate { menuOpen = false; soon.Start(); };
        menu.Items.Add(Program.Item(open.Count == 0 ? "Open " + name : "Open another window", () => Launch(id)));
        menu.Items.Add(Program.Item(pins.Contains(id) ? "Remove from the dock" : "Keep in the dock", () => Pin(id)));
        if (open.Count > 0) menu.Items.Add(Program.Item(open.Count == 1 ? "Close window" : "Close all windows", () => open.ForEach(window => Native.PostMessage(window, 0x10, IntPtr.Zero, IntPtr.Zero))));

        var holder = (Grid)Holder(button);
        if (open.Count > 0)
            holder.Children.Add(new Border
            {
                Width = open.Contains(front) ? 16 : 6, Height = 3, CornerRadius = new CornerRadius(1.5),
                Background = new SolidColorBrush(open.Contains(front) ? Color.FromRgb(0x00, 0x67, 0xC0) : Color.FromArgb(0x80, 0, 0, 0)),
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 5), IsHitTestVisible = false,
            });
        return holder;
    }

    static string AppName(string id)
    {
        if (Native.IsPath(id)) return FileVersionInfo.GetVersionInfo(id).FileDescription ?? System.IO.Path.GetFileNameWithoutExtension(id);
        return Native.DisplayName(id) ?? id;
    }

    static void Click(string id, List<IntPtr> open)
    {
        if (open.Count == 0) Launch(id);
        else if (!open.Contains(Native.GetForegroundWindow())) Native.Activate(open[0]);
        else if (open.Count == 1) Native.ShowWindow(open[0], 6); // already in front: minimise it
        else Native.Activate(open[open.Count - 1]); // go through its windows
    }

    static void Launch(string id)
    {
        try
        {
            if (Native.IsPath(id)) Process.Start(id); else Process.Start("explorer.exe", Native.ShellPath(id));
        }
        catch (System.ComponentModel.Win32Exception) { } // the program is gone, or the person said no
    }

    void Pin(string id)
    {
        if (!pins.Remove(id)) pins.Add(id);
        File.WriteAllLines(PinFile, pins);
        drawn = null; // drawn again when the menu closes
    }

    static Rectangle Square(double size, double radius, double left, double top, Color from, Color to)
    {
        var square = new Rectangle { Width = size, Height = size, RadiusX = radius, RadiusY = radius, Fill = new LinearGradientBrush(from, to, 45) };
        Canvas.SetLeft(square, left);
        Canvas.SetTop(square, top);
        return square;
    }

    static UIElement StartPicture()
    {
        var canvas = new Canvas { Width = 34, Height = 34 };
        foreach (double left in new[] { 0.0, 18 })
            foreach (double top in new[] { 0.0, 18 })
                canvas.Children.Add(Square(16, 2, left, top, Color.FromRgb(0x5C, 0xC8, 0xF8), Color.FromRgb(0x0A, 0x6C, 0xC4)));
        return canvas;
    }

    static UIElement TaskViewPicture()
    {
        var canvas = new Canvas { Width = 34, Height = 34 };
        canvas.Children.Add(Square(22, 2, 12, 3, Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xC2, 0xC6, 0xCC)));
        canvas.Children.Add(Square(22, 2, 0, 10, Color.FromRgb(0x4A, 0x4A, 0x4A), Color.FromRgb(0x16, 0x16, 0x16)));
        return canvas;
    }
}

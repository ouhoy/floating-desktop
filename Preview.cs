using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.WindowsAndMessaging;

namespace FloatingDesktop;

/// The live pictures of an app's windows that appear above its icon, like on the taskbar.
partial class Preview : Overlay
{
    const double MaxWidth = 220, MaxHeight = 110;

    readonly TaskbarAcrylic acrylic = new();
    readonly StackPanel cards = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    readonly Grid root;
    readonly DispatcherQueueTimer wait;
    readonly List<nint> pictures = [];
    Subject? next;
    bool light = true, leaving;
    string drawn = "";

    /// What the mouse is on: its name, or the windows of an app that is open.
    public record Subject(FrameworkElement Owner, string Name, List<HWND> Windows, string App, int Centre, bool Below);

    public Subject? For { get; private set; }

    public Preview() : base("Window previews")
    {
        var corners = new CornerRadius(8);
        root = new Grid
        {
            Children =
            {
                new SystemBackdropElement { SystemBackdrop = acrylic, CornerRadius = corners },
                new Border { CornerRadius = corners, BorderThickness = new Thickness(1), Style = (Style)App.Current.Resources["PanelEdgeStyle"] },
                cards,
            },
        };
        Content = root;
        root.PointerEntered += (_, _) => { leaving = false; wait!.Stop(); };
        root.PointerExited += (_, _) => Leave();
        wait = DispatcherQueue.GetForCurrentThread().CreateTimer();
        wait.IsRepeating = false;
        wait.Tick += (_, _) => { if (leaving) Close(); else if (next != null && !Panels.HasMenu && !Bar.HasMenu && !Panels.HasPanel) Open(next); };
    }

    public void SetLight(bool value)
    {
        light = value;
        root.RequestedTheme = value ? ElementTheme.Light : ElementTheme.Dark;
        acrylic.Light = value;
    }

    /// The mouse is on something: wait a moment, unless a preview is already open.
    public void Hover(Subject on)
    {
        if (on.Windows.Count == 0 && string.IsNullOrWhiteSpace(on.Name)) { Close(); return; } // an app that gave its icon no label
        (next, leaving) = (on, false);
        wait.Stop();
        if (For != null) { Open(on); return; }
        wait.Interval = TimeSpan.FromMilliseconds(on.Windows.Count > 0 ? 400 : 600);
        wait.Start();
    }

    /// The mouse left: stay for a moment, so that it can move from the icon into the preview.
    public void Leave()
    {
        leaving = true;
        wait.Stop();
        wait.Interval = TimeSpan.FromMilliseconds(250);
        wait.Start();
    }

    public new void Close()
    {
        wait.Stop();
        (For, next, drawn) = (null, null, "");
        Forget();
        AppWindow.Hide();
    }

    void Forget()
    {
        foreach (nint picture in pictures) PInvoke.DwmUnregisterThumbnail(picture);
        pictures.Clear();
    }

    public async void Open(Subject on)
    {
        string now = on.App + on.Name + on.Centre + string.Join("|", on.Windows.Select(window => $"{(nint)window} {Apps.Title(window)}"));
        if (now == drawn && For?.Owner == on.Owner) return;
        bool fresh = For == null;
        (For, drawn) = (on, now);

        var frames = new List<(HWND Window, Border Frame)>();
        var content = new List<UIElement>();
        bool list = on.Windows.Count * 170 > ScreenWidth / Scale; // too many for pictures: only their names, below each other
        cards.Orientation = list ? Orientation.Vertical : Orientation.Horizontal;
        if (on.Windows.Count == 0) content.Add(new TextBlock { Text = on.Name, FontFamily = Fonts.Text, FontSize = 12, Margin = new Thickness(5, 2, 5, 4) });
        else
        {
            var icon = await Apps.Icon(on.App, on.Windows.FirstOrDefault(), (int)Math.Round(16 * Scale), light);
            if (drawn != now) return; // moved on to another icon meanwhile
            foreach (var window in on.Windows)
            {
                var (width, height) = list ? (MaxWidth, 0) : Fit(window);
                var frame = new Border { HorizontalAlignment = HorizontalAlignment.Center, Width = width, Height = height };
                frames.Add((window, frame));
                content.Add(Card(window, frame, icon));
            }
        }
        Forget();
        cards.Children.Clear();
        foreach (var part in content) cards.Children.Add(part);

        double scale = Scale;
        cards.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        var size = cards.DesiredSize;
        int w = (int)Math.Ceiling(size.Width * scale), h = (int)Math.Ceiling(size.Height * scale);
        int gap = (int)((on.Windows.Count > 0 ? 12 : 6) * scale);
        int x = Math.Clamp(on.Centre - w / 2, gap, Math.Max(gap, ScreenWidth - w - gap));
        AppWindow.MoveAndResize(new(x, on.Below ? Panels.BarBottom : Panels.DockTop - h - gap, w, h));
        AppWindow.Show(false);
        root.UpdateLayout();
        if (fresh) FadeIn();
        if (!list) foreach (var (window, frame) in frames) Paint(window, frame, scale);
    }

    void FadeIn()
    {
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(83) };
        Storyboard.SetTarget(fade, root);
        Storyboard.SetTargetProperty(fade, "Opacity");
        new Storyboard { Children = { fade } }.Begin();
    }

    /// The size of the picture: as big as fits, never bigger than the window itself.
    unsafe (double, double) Fit(HWND window)
    {
        SIZE size = default;
        if (PInvoke.DwmRegisterThumbnail(Handle, window, out nint picture).Succeeded)
        {
            PInvoke.DwmQueryThumbnailSourceSize(picture, out size);
            PInvoke.DwmUnregisterThumbnail(picture);
        }
        if (size.cx <= 0 || size.cy <= 0) return (MaxWidth, MaxHeight);
        double by = Math.Min(1 / Scale, Math.Min(MaxWidth / size.cx, MaxHeight / size.cy));
        return (Math.Round(size.cx * by), Math.Round(size.cy * by));
    }

    void Paint(HWND window, Border frame, double scale)
    {
        if (PInvoke.DwmRegisterThumbnail(Handle, window, out nint picture).Failed) return;
        pictures.Add(picture);
        var at = frame.TransformToVisual(root).TransformPoint(default);
        int left = (int)Math.Round(at.X * scale), top = (int)Math.Round(at.Y * scale);
        PInvoke.DwmUpdateThumbnailProperties(picture, new DWM_THUMBNAIL_PROPERTIES
        {
            dwFlags = PInvoke.DWM_TNP_RECTDESTINATION | PInvoke.DWM_TNP_VISIBLE | PInvoke.DWM_TNP_OPACITY,
            rcDestination = new RECT(left, top, left + (int)Math.Round(frame.Width * scale), top + (int)Math.Round(frame.Height * scale)),
            fVisible = true, opacity = 255,
        });
    }

    Button Card(HWND window, Border frame, ImageSource? icon)
    {
        string title = Apps.Title(window);
        var close = new Button
        {
            Content = new FontIcon { Glyph = "\uE8BB", FontSize = 10 }, Width = 32, Height = 32, Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right, Opacity = 0, Style = (Style)App.Current.Resources["PreviewCloseButton"],
        };
        AutomationProperties.SetName(close, "Close " + title);
        close.Click += (_, _) => PInvoke.PostMessage(window, PInvoke.WM_CLOSE, 0, 0);

        var text = new TextBlock { Text = title, FontFamily = Fonts.Text, FontSize = 14, Style = (Style)App.Current.Resources["QuietText"], TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 0, 0) };
        var head = new Grid { Height = 32, Children = { new Image { Source = icon, Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Left }, text, close } };
        var body = new StackPanel { Width = Math.Max(frame.Width, 120), Margin = new Thickness(8, 0, 8, 8), Children = { head, frame } };

        var card = new Button { Content = body, CornerRadius = new CornerRadius(4), Padding = new Thickness(0), Style = (Style)App.Current.Resources["TaskbarButton"] };
        AutomationProperties.SetName(card, title);
        void Closable(bool on) { close.Opacity = on ? 1 : 0; text.Margin = new Thickness(24, 0, on ? 32 : 0, 0); }
        card.PointerEntered += (_, _) => Closable(true);
        card.PointerExited += (_, _) => Closable(false);
        card.Click += (_, _) => { Close(); Apps.Activate(window); };
        return card;
    }
}

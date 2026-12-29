using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;

namespace FloatingDesktop;

/// The live pictures of an app's windows that appear above its icon, like on the taskbar.
partial class Preview : Overlay
{
    const double Gap = 12, MaxWidth = 220, MaxHeight = 110;

    readonly TaskbarAcrylic acrylic = new();
    readonly StackPanel cards = new() { Orientation = Orientation.Horizontal, Padding = new Thickness(4) };
    readonly Grid root;
    readonly DispatcherQueueTimer wait;
    readonly List<nint> pictures = [];
    DockButton? next;
    bool light = true, leaving;
    string drawn = "";

    public DockButton? For { get; private set; }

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
        wait.Tick += (_, _) => { if (leaving) Close(); else if (next != null) Open(next); };
    }

    public void SetLight(bool value)
    {
        light = value;
        root.RequestedTheme = value ? ElementTheme.Light : ElementTheme.Dark;
        acrylic.Light = value;
    }

    /// The mouse is on an icon: wait a moment, unless a preview is already open.
    public void Hover(DockButton button)
    {
        (next, leaving) = (button, false);
        wait.Stop();
        if (button.Windows.Count == 0) { Close(); return; }
        if (For != null) { Open(button); return; }
        wait.Interval = TimeSpan.FromMilliseconds(400);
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

    public async void Open(DockButton button)
    {
        if (button.Windows.Count == 0) { Close(); return; }
        string now = button.Id + string.Join("|", button.Windows.Select(window => $"{(nint)window} {Apps.Title(window)}"));
        if (now == drawn) return;
        bool fresh = For == null;
        (For, drawn) = (button, now);
        Forget();
        cards.Children.Clear();

        var frames = new List<(HWND Window, Border Frame)>();
        var icon = await Apps.Icon(button.Id, (int)Math.Round(16 * Scale), light);
        if (drawn != now) return; // moved on to another icon meanwhile
        foreach (var window in button.Windows)
        {
            var frame = new Border { HorizontalAlignment = HorizontalAlignment.Center };
            frames.Add((window, frame));
            var (width, height) = Fit(window);
            (frame.Width, frame.Height) = (width, height);
            cards.Children.Add(Card(window, frame, icon));
        }

        double scale = Scale;
        cards.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        var size = cards.DesiredSize;
        int w = (int)Math.Ceiling(size.Width * scale), h = (int)Math.Ceiling(size.Height * scale);
        int centre = App.Current.CentreOf(button);
        int x = Math.Clamp(centre - w / 2, (int)(Gap * scale), Math.Max((int)(Gap * scale), ScreenWidth - w - (int)(Gap * scale)));
        AppWindow.MoveAndResize(new(x, Panels.DockTop - h - (int)(Gap * scale), w, h));
        AppWindow.Show(false);
        root.UpdateLayout();
        if (fresh)
        {
            var slide = new DoubleAnimation { From = 8, To = 0, Duration = TimeSpan.FromMilliseconds(167), EasingFunction = new CubicEase() };
            var move = new TranslateTransform();
            cards.RenderTransform = move;
            Storyboard.SetTarget(slide, move);
            Storyboard.SetTargetProperty(slide, "Y");
            new Storyboard { Children = { slide } }.Begin();
        }
        foreach (var (window, frame) in frames) Paint(window, frame, scale);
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

        var text = new TextBlock { Text = title, FontFamily = Fonts.Text, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 32, 0) };
        var head = new Grid { Height = 32, Children = { new Image { Source = icon, Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Left }, text, close } };
        var body = new StackPanel { Width = Math.Max(frame.Width, 140), Margin = new Thickness(8, 0, 8, 8), Children = { head, frame } };

        var card = new Button { Content = body, CornerRadius = new CornerRadius(4), Style = (Style)App.Current.Resources["TaskbarButton"] };
        AutomationProperties.SetName(card, title);
        card.PointerEntered += (_, _) => close.Opacity = 1;
        card.PointerExited += (_, _) => close.Opacity = 0;
        card.Click += (_, _) => { Close(); Apps.Activate(window); };
        return card;
    }
}

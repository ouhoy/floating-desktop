using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace FloatingDesktop;

/// Weather on the left; the apps' icons, the status icons and the time on the right, straight on the wallpaper.
partial class TopBar : Bar
{
    const double Height = 48; // the taskbar's: that spends moments up here, invisibly, and must not take more of the screen than this bar
    const double Space = 9; // on both sides of everything, which makes the same 18 between any two icons

    readonly Grid root;
    readonly Preview preview;
    readonly Button weather, status, time, bell;
    readonly StackPanel right, tray = Row(), others = Row(), icons = Row();
    readonly Image picture = new() { Width = 20, Height = 20 };
    readonly TextBlock degrees = Words(FontWeights.Medium), sky = Words(FontWeights.Normal), clock = Words(FontWeights.Medium);
    readonly Dictionary<Tray.Item, (Button Button, byte[] Drawn, ElementTheme Theme)> apps = [];
    readonly SolidColorBrush cutOut = new(); // the wallpaper's colour, for the letters on the keyboard badge
    string shownPicture = "", shownIcons = "", shownOthers = "";
    int ticks;

    public TopBar(Preview preview) : base("Top bar", PInvoke.ABE_TOP, Height)
    {
        this.preview = preview;
        degrees.Margin = new Thickness(8, 0, 8, 2);
        weather = Part("Weather", new StackPanel { Orientation = Orientation.Horizontal, Children = { picture, degrees, sky } }, _ => App.Press(VIRTUAL_KEY.VK_LWIN, VIRTUAL_KEY.VK_W));
        weather.HorizontalAlignment = HorizontalAlignment.Left;

        status = Part("Quick settings", icons, x => Panels.FromTop(x, () => App.Press(VIRTUAL_KEY.VK_LWIN, VIRTUAL_KEY.VK_A)));
        ((Border)status.Content).Padding = default; // every icon in it brings its own
        status.PointerWheelChanged += (_, e) => App.Press(e.GetCurrentPoint(status).Properties.MouseWheelDelta > 0 ? VIRTUAL_KEY.VK_VOLUME_UP : VIRTUAL_KEY.VK_VOLUME_DOWN); // as on the taskbar
        void Notifications(int x) => Panels.FromTop(x, () => App.Press(VIRTUAL_KEY.VK_LWIN, VIRTUAL_KEY.VK_N));
        time = Part("Calendar and notifications", clock, Notifications);
        bell = Part("Notifications", Symbol("\uEA8F"), Notifications);
        foreach (var hidden in new[] { weather, bell }) hidden.Visibility = Visibility.Collapsed;

        right = Row();
        right.HorizontalAlignment = HorizontalAlignment.Right;
        foreach (var part in new FrameworkElement[] { tray, others, status, bell, time }) { right.Children.Add(part); part.SizeChanged += (_, _) => Fit(); }
        weather.SizeChanged += (_, _) => Fit();
        right.LayoutUpdated += (_, _) => { foreach (var (item, app) in apps) item.Place = PlaceOf(app.Button); };
        right.ActualThemeChanged += (_, _) => ShowTray();
        // The words end 12 from the edge of the screen, exactly above the dock's edge.
        root = new Grid { Padding = new Thickness(Dock.Gap - Space, 0, Dock.Gap - Space, 0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { weather, right } };
        root.RightTapped += (_, e) => Menu(root, e.GetPosition(root));
        Content = root;
        Typography.SetNumeralAlignment(clock, FontNumeralAlignment.Tabular); // or the icons would move a little every time the minute changes
        Tick();
    }

    static StackPanel Row() => new() { Orientation = Orientation.Horizontal };

    static TextBlock Words(Windows.UI.Text.FontWeight weight) => new() { FontFamily = Fonts.Text, FontSize = 14, FontWeight = weight, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) /* capitals exactly level with the icons */ };

    static TextBlock Symbol(string symbol) => new()
    {
        Text = symbol, FontFamily = Fonts.IsBattery(symbol) && Fonts.Battery is { } battery ? battery : Fonts.Symbols, FontSize = Fonts.IsLow(symbol) ? 16 : 14,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false,
    };

    /// click gets the middle of the button, in pixels.
    Button Part(string name, FrameworkElement content, Action<int> click)
    {
        // The plate behind a button is the button's own background, so the content brings the space around it.
        var button = new Button { Content = new Border { Padding = new Thickness(Space, 0, Space, 0), Child = content }, Height = 40, Padding = default, CornerRadius = new CornerRadius(4), Style = (Style)App.Current.Resources["TaskbarButton"] };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => { preview.Close(); click(CentreOf(button)); };
        button.PointerEntered += (_, _) => { if (button != status) preview.Hover(new(button, button.Tag as string ?? name, [], "", CentreOf(button), Below: true)); };
        button.PointerExited += (_, _) => preview.Leave();
        return button;
    }

    protected override void OnPlaced(RECT where) => Panels.BarBottom = where.bottom;

    public void Tick()
    {
        string text = DateTime.Now.ToString("ddd d MMM  HH:mm");
        if (clock.Text != text) clock.Text = text;
        time.Tag = DateTime.Now.ToString("D");
        if (ticks++ % 10 == 1) OnWallpaper();
    }

    public void Show(Taskbar.Contents contents)
    {
        if (contents.Weather.FindIndex(Weather.IsTemperature) is var at and >= 0 && at + 1 < contents.Weather.Count) ShowWeather(contents.Weather[at], contents.Weather[at + 1]);

        List<Taskbar.StatusIcon> group = [], single = [];
        Taskbar.StatusIcon? news = null;
        foreach (var icon in contents.Icons.Where(icon => icon.Text.Length > 0))
        {
            if (icon.Kind == "OmniButtonRight") news = icon;
            else if (icon.Kind is "OmniButtonLeft" or "ShowDesktopButton" || icon.Text[0] is "\uE971" or "\uE972" or "\uE70D" or "\uE70E") continue; // the date and time, the corner that shows the desktop, and the arrow to the hidden icons, which are all here already
            else if (icon.Kind is "AccentButton" or "OmniButtonCenter" && !Fonts.IsPrivacy(icon.Text[0])) group.Add(icon); // network, volume, battery
            else single.Add(icon); // keyboard language, touch keyboard, pen, microphone in use, ...
        }
        bell.Visibility = news != null && Regex.IsMatch(news.Name, @"\d") ? Visibility.Visible : Visibility.Collapsed; // "2 new notifications"
        if (bell.Visibility == Visibility.Visible) (bell.Tag, ((TextBlock)((Border)bell.Content).Child).Text) = (news!.Name, news.Text[^1]);

        static string All(List<Taskbar.StatusIcon> list) => string.Join("|", list.Select(icon => string.Concat(icon.Text) + icon.Colour + icon.Name));
        if (All(group) != shownIcons)
        {
            shownIcons = All(group);
            icons.Children.Clear();
            foreach (var icon in group)
            {
                var cell = Draw(icon);
                string label = icon.Name[(icon.Name.IndexOf(' ') + 1)..]; // without the leading "Network", "Volume" or "Power"
                cell.PointerEntered += (_, _) => preview.Hover(new(cell, label, [], "", CentreOf(cell), Below: true)); // each icon has its own label, as on the taskbar
                icons.Children.Add(cell);
            }
        }
        if (All(single) != shownOthers)
        {
            shownOthers = All(single);
            others.Children.Clear();
            foreach (var icon in single)
            {
                var button = Part(icon.Name.Replace("Tray Input Indicator ", ""), IsSymbol(icon.Text[0]) ? Symbol(icon.Text[^1]) : Badge(Letters(icon.Text)), x => Panels.FromTop(x, () => _ = Taskbar.Press(icon.Name), byTaskbar: true));
                button.PointerEntered += (_, _) => Panels.Prepare();
                others.Children.Add(button);
            }
        }
    }

    static bool IsSymbol(string text) => text.Length == 1 && text[0] is >= '\uE000' and <= '\uF8FF';

    /// Two characters are drawn on top of each other: a faint full icon below the real level, or the battery's outline and its filling. The battery can have its percentage next to it.
    static Grid Draw(Taskbar.StatusIcon icon)
    {
        var cell = new Grid { Padding = new Thickness(Space, 0, Space, 0), ColumnSpacing = 6, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto } } };
        foreach (string text in icon.Text.Where(IsSymbol)) cell.Children.Add(Symbol(text));
        if (cell.Children.Count == 2)
        {
            if (!Fonts.IsBattery(icon.Text[1])) cell.Children[0].Opacity = 0.36;
            else if (icon.Colour is { } colour && Tint(colour) is { } tint) ((TextBlock)cell.Children[1]).Style = (Style)App.Current.Resources[tint];
        }
        if (icon.Text.FirstOrDefault(text => !IsSymbol(text)) is not { } percentage) { cell.ColumnSpacing = 0; return cell; }
        var words = Words(FontWeights.Medium);
        words.Text = percentage;
        Grid.SetColumn(words, 1);
        cell.Children.Add(words);
        return cell;
    }

    /// The taskbar's colour is chosen for its own background. This gives the same one for the wallpaper: charging green, saving yellow, low red.
    static string? Tint(uint colour)
    {
        int r = (int)(colour >> 16 & 0xFF), g = (int)(colour >> 8 & 0xFF), b = (int)(colour & 0xFF);
        return Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) < 24 ? null : g > r ? "GoodText" : g > r / 2 ? "CautionText" : "CriticalText";
    }

    /// The keyboard language: letters cut out of a small plate.
    Border Badge(string letters) => new()
    {
        MinWidth = 22, Height = 16, CornerRadius = new CornerRadius(5), Padding = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, Style = (Style)App.Current.Resources["Badge"],
        Child = new TextBlock { Text = letters, FontFamily = Fonts.Text, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = cutOut, IsTextScaleFactorEnabled = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, letters[0] is >= '\u0590' and < '\u0800' ? -3 : -1, 0, 0) /* Arabic letters reach further down */ },
    };

    /// As short as on a Mac: "ENG" is "A", "FRA" is "FR". Two keyboards for one language ("ENG" above "UK") show the country, and other scripts keep their own sign.
    public static string Letters(string[] text)
    {
        if (text.Length > 1 && text[1].Length < 4) return text[1];
        if (text[0] == "ENG") return "A";
        bool Is(string name) => name.Equals(text[0], StringComparison.OrdinalIgnoreCase);
        return CultureInfo.GetCultures(CultureTypes.NeutralCultures).FirstOrDefault(language => Is(language.ThreeLetterISOLanguageName) || Is(language.ThreeLetterWindowsLanguageName))?.TwoLetterISOLanguageName.ToUpperInvariant() ?? text[0];
    }

    /// The icons that apps put near the clock, the newest on the left.
    public void ShowTray()
    {
        var items = Tray.Items;
        foreach (var gone in apps.Keys.Except(items).ToList())
        {
            tray.Children.Remove(apps[gone].Button);
            if (preview.For?.Owner == apps[gone].Button) preview.Close();
            apps.Remove(gone);
        }
        foreach (var item in items)
        {
            if (!apps.TryGetValue(item, out var app))
            {
                app = (NewButton(item), [], default);
                tray.Children.Insert(0, app.Button);
            }
            if (app.Button.Tag as string != item.Tip) { app.Button.Tag = item.Tip; AutomationProperties.SetName(app.Button, item.Tip); }
            if (app.Drawn != item.Pixels || app.Theme != right.ActualTheme)
            {
                (app.Drawn, app.Theme) = (item.Pixels, right.ActualTheme);
                ((Image)((Border)app.Button.Content).Child).Source = Apps.Picture(Tray.IsSymbol(item.Pixels) ? Tray.Coloured(item.Pixels, app.Theme == ElementTheme.Light) : item.Pixels, item.Width, item.Height);
            }
            apps[item] = app;
        }
        Fit();
    }

    Button NewButton(Tray.Item item)
    {
        long last = 0;
        void Tell(params uint[] events) => Panels.FromTop(0, () => Tray.Tell(item, events)); // many apps look where the taskbar is and open next to it
        var button = Part(item.Tip, new Image { Width = 16, Height = 16 }, _ =>
        {
            bool twice = Environment.TickCount64 - last < PInvoke.GetDoubleClickTime();
            last = twice ? 0 : Environment.TickCount64;
            if (twice) Tell(PInvoke.WM_LBUTTONDBLCLK, PInvoke.WM_LBUTTONUP); else Tell(PInvoke.WM_LBUTTONDOWN, PInvoke.WM_LBUTTONUP, Tray.Select);
        });
        button.RightTapped += (_, e) => { e.Handled = true; preview.Close(); Tell(PInvoke.WM_RBUTTONDOWN, PInvoke.WM_RBUTTONUP, PInvoke.WM_CONTEXTMENU); };
        button.PointerPressed += (_, e) => { if (e.GetCurrentPoint(button).Properties.IsMiddleButtonPressed) Tell(PInvoke.WM_MBUTTONDOWN, PInvoke.WM_MBUTTONUP); };
        button.PointerEntered += (_, _) => { if (item.OwnLabel) preview.Close(); Tray.Tell(item, item.OwnLabel ? [PInvoke.WM_MOUSEMOVE, Tray.PopupOpen] : [PInvoke.WM_MOUSEMOVE]); };
        button.PointerExited += (_, _) => { if (item.OwnLabel) Tray.Tell(item, Tray.PopupClose); };
        return button;
    }

    /// When there is no room for all the apps' icons, the leftmost ones go, like on a Mac.
    void Fit()
    {
        double room = root.ActualWidth - weather.ActualWidth - right.Children.Cast<FrameworkElement>().Where(part => part != tray).Sum(part => part.ActualWidth) - 40;
        int most = (int)(room / (16 + 2 * Space));
        for (int i = 0; i < tray.Children.Count; i++) tray.Children[i].Visibility = tray.Children.Count - i <= most ? Visibility.Visible : Visibility.Collapsed;
    }

    async void ShowWeather(string temperature, string words)
    {
        (degrees.Text, sky.Text) = (temperature, words);
        weather.Visibility = Visibility.Visible;
        // ponytail: night from the clock, not the real sunset; good enough to choose between a sun and a moon.
        string wanted = Weather.Picture(words, DateTime.Now.Hour is < 7 or >= 19);
        if (wanted == shownPicture) return;
        shownPicture = wanted;
        if (await Weather.Load(wanted) is { } drawing) picture.Source = drawing; else shownPicture = "";
    }

    /// Dark text on a light wallpaper, white text on a dark one, for each side by itself.
    public void OnWallpaper()
    {
        if (!AppWindow.IsVisible) return;
        // The bar's own words are in the picture too, so it takes a clear difference to change their colour. Otherwise a grey wallpaper would make them flicker.
        static ElementTheme Theme(Windows.UI.Color behind, ElementTheme now) => Brightness(behind) > (now == ElementTheme.Light ? 0.48 : 0.62) ? ElementTheme.Light : ElementTheme.Dark;
        int left = (int)(Math.Max(140, weather.ActualWidth) * Scale), side = (int)(Math.Max(280, right.ActualWidth) * Scale);
        weather.RequestedTheme = Theme(Wallpaper(0, left), weather.RequestedTheme);
        var colour = Wallpaper(ScreenWidth - side, side);
        right.RequestedTheme = Theme(colour, right.RequestedTheme);
        double dim = right.RequestedTheme == ElementTheme.Light ? 1 : Math.Min(1, 0.35 / Math.Max(0.01, Brightness(colour))); // easy to read on the white plate
        var letters = Windows.UI.Color.FromArgb(255, (byte)(colour.R * dim), (byte)(colour.G * dim), (byte)(colour.B * dim));
        if (Math.Abs(letters.R - cutOut.Color.R) + Math.Abs(letters.G - cutOut.Color.G) + Math.Abs(letters.B - cutOut.Color.B) > 30) cutOut.Color = letters; // a mouse on the bar changes the average a little
    }

    static double Brightness(Windows.UI.Color colour) => (0.299 * colour.R + 0.587 * colour.G + 0.114 * colour.B) / 255;

    /// The average colour of a part of the bar.
    unsafe Windows.UI.Color Wallpaper(int left, int width)
    {
        var screen = PInvoke.GetDC(default);
        var memory = PInvoke.CreateCompatibleDC(screen);
        var small = PInvoke.CreateCompatibleBitmap(screen, 16, 1);
        var old = PInvoke.SelectObject(memory, new HGDIOBJ(small.Value));
        PInvoke.SetStretchBltMode(memory, STRETCH_BLT_MODE.HALFTONE);
        PInvoke.StretchBlt(memory, 0, 0, 16, 1, screen, left, 0, width, (int)(Height * Scale), ROP_CODE.SRCCOPY);
        PInvoke.SelectObject(memory, old);
        var info = new BITMAPINFO { bmiHeader = { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = 16, biHeight = -1, biPlanes = 1, biBitCount = 32 } };
        var bits = new byte[64];
        fixed (byte* first = bits) PInvoke.GetDIBits(memory, small, 0, 1, first, &info, DIB_USAGE.DIB_RGB_COLORS);
        PInvoke.DeleteObject(new HGDIOBJ(small.Value));
        PInvoke.DeleteDC(memory);
        PInvoke.ReleaseDC(default, screen);
        byte Average(int part) => (byte)Enumerable.Range(0, 16).Average(i => bits[i * 4 + part]);
        return Windows.UI.Color.FromArgb(255, Average(2), Average(1), Average(0));
    }
}

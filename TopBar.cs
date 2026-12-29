using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace FloatingDesktop;

/// Weather on the left; status icons and the time on the right, straight on the wallpaper.
partial class TopBar : Bar
{
    const double Height = 44;

    readonly Grid root;
    readonly Preview preview;
    readonly Button weather, chevron, language, status, time, bell;
    readonly StackPanel right, icons = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly Image picture = new() { Width = 24, Height = 24 };
    readonly TextBlock degrees = Words(FontWeights.SemiBold), sky = Words(FontWeights.Normal), clock = Words(FontWeights.SemiBold), keyboard = Words(FontWeights.Normal);
    string shownPicture = "", shownIcons = "";
    string chevronName = "", keyboardName = "";
    int ticks;

    public TopBar(Preview preview) : base("Top bar", PInvoke.ABE_TOP, Height)
    {
        this.preview = preview;
        degrees.Margin = new Thickness(10, 0, 8, 2);
        weather = Part("Weather", new StackPanel { Orientation = Orientation.Horizontal, Children = { picture, degrees, sky } }, () => App.Press(VIRTUAL_KEY.VK_LWIN, VIRTUAL_KEY.VK_W));
        weather.HorizontalAlignment = HorizontalAlignment.Left;
        weather.Visibility = Visibility.Collapsed;

        chevron = Part("Show hidden icons", Symbol("\uE972"), () => { Panels.Expect(CentreOf(chevron!), below: true); _ = Taskbar.Press(chevronName); });
        language = Part("Keyboard language", keyboard, () => { Panels.Expect(CentreOf(language!), below: true); _ = Taskbar.Press(keyboardName); });
        status = Part("Quick settings", icons, () => App.Press(VIRTUAL_KEY.VK_LWIN, VIRTUAL_KEY.VK_A));
        status.Padding = new Thickness(4, 0, 4, 0);
        status.PointerWheelChanged += (_, e) => App.Press(e.GetCurrentPoint(status).Properties.MouseWheelDelta > 0 ? VIRTUAL_KEY.VK_VOLUME_UP : VIRTUAL_KEY.VK_VOLUME_DOWN); // as on the taskbar
        time = Part("Calendar and notifications", clock, () => App.Press(VIRTUAL_KEY.VK_LWIN, VIRTUAL_KEY.VK_N));
        bell = Part("Notifications", Symbol("\uEA8F"), () => App.Press(VIRTUAL_KEY.VK_LWIN, VIRTUAL_KEY.VK_N));
        foreach (var hidden in new[] { chevron, language, bell }) hidden.Visibility = Visibility.Collapsed;

        right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { chevron, language, status, bell, time } };
        root = new Grid { Padding = new Thickness(4, 0, 4, 0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { weather, right } };
        Content = root;
        Tick();
    }

    static TextBlock Words(Windows.UI.Text.FontWeight weight) => new() { FontFamily = Fonts.Text, FontSize = 14, FontWeight = weight, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) /* capitals exactly level with the icons */ };

    static TextBlock Symbol(string symbol) => new()
    {
        Text = symbol, FontFamily = Fonts.IsBattery(symbol) && Fonts.Battery is { } battery ? battery : Fonts.Symbols, FontSize = 16,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false,
    };

    Button Part(string name, FrameworkElement content, Action click)
    {
        // The plate behind a button is the button's own background, so the content brings the space around it.
        var button = new Button { Content = new Border { Padding = new Thickness(8, 0, 8, 0), Child = content }, Height = 36, CornerRadius = new CornerRadius(4), Style = (Style)App.Current.Resources["TaskbarButton"] };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => { preview.Close(); click(); };
        button.PointerEntered += (_, _) => { if (button != status) preview.Hover(new(button, button.Tag as string ?? name, [], "", CentreOf(button), Below: true)); };
        button.PointerExited += (_, _) => preview.Leave();
        return button;
    }

    protected override void OnPlaced(RECT where) => Panels.BarBottom = where.bottom;

    public void Tick()
    {
        var culture = CultureInfo.CurrentCulture;
        var (date, hour) = (DayMonth(culture.DateTimeFormat.ShortDatePattern), HourMinute(culture.DateTimeFormat.ShortTimePattern));
        string text = DateTime.Now.ToString($"ddd {date}'   '{hour}", culture);
        if (clock.Text != text) clock.Text = text;
        time.Tag = DateTime.Now.ToString("D", culture);
        if (ticks++ % 20 == 1) OnWallpaper();
    }

    public void Show(Taskbar.Contents contents)
    {
        if (contents.Weather.FindIndex(Weather.IsTemperature) is var at and >= 0 && at + 1 < contents.Weather.Count) ShowWeather(contents.Weather[at], contents.Weather[at + 1]);

        static bool IsSymbol(string text) => text.Length == 1 && text[0] is >= '\uE000' and <= '\uF8FF';
        var shown = new List<Taskbar.StatusIcon>();
        Taskbar.StatusIcon? more = null, typing = null, news = null;
        foreach (var icon in contents.Icons.Where(icon => icon.Text.Length > 0))
        {
            if (icon.Kind == "OmniButtonRight") news = icon;
            else if (icon.Kind is "OmniButtonLeft" or "ShowDesktopButton") continue; // the date and time, and the corner that shows the desktop
            else if (icon.Text[0] is "\uE971" or "\uE972" or "\uE70D" or "\uE70E") more = icon;
            else if (icon.Text.All(IsSymbol)) shown.Add(icon);
            else typing ??= icon;
        }
        Show(chevron, more, ref chevronName);
        Show(language, typing, ref keyboardName);
        if (typing != null) keyboard.Text = typing.Text[0];
        string ignored = "";
        Show(bell, news != null && Regex.IsMatch(news.Name, @"\d") ? news : null, ref ignored); // "2 new notifications"
        if (bell.Visibility == Visibility.Visible && ((Border)bell.Content).Child is TextBlock symbol) symbol.Text = news!.Text[^1];

        string now = string.Join("|", shown.Select(icon => string.Concat(icon.Text) + icon.Colour + icon.Name));
        if (now == shownIcons) return;
        shownIcons = now;
        icons.Children.Clear();
        foreach (var icon in shown) icons.Children.Add(Draw(icon));
        foreach (var (cell, icon) in icons.Children.Cast<Grid>().Zip(shown)) // each icon has its own label, as on the taskbar
            cell.PointerEntered += (_, _) => preview.Hover(new(cell, icon.Name[(icon.Name.IndexOf(' ') + 1)..], [], "", CentreOf(cell), Below: true)); // without the leading "Network", "Volume" or "Power"
    }

    static void Show(Button button, Taskbar.StatusIcon? icon, ref string name)
    {
        button.Visibility = icon == null ? Visibility.Collapsed : Visibility.Visible;
        if (icon == null || icon.Name == name) return;
        name = icon.Name;
        button.Tag = name;
    }

    /// Two characters are drawn on top of each other: a faint full icon below the real level, or the battery's outline and its filling.
    static Grid Draw(Taskbar.StatusIcon icon)
    {
        var cell = new Grid { Width = 28, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        foreach (string text in icon.Text) cell.Children.Add(Symbol(text));
        if (icon.Text.Length == 2)
        {
            if (!Fonts.IsBattery(icon.Text[1])) cell.Children[0].Opacity = 0.36;
            else if (icon.Colour is { } colour && Tint(colour) is { } tint) ((TextBlock)cell.Children[1]).Style = (Style)App.Current.Resources[tint];
        }
        return cell;
    }

    /// The taskbar's colour is chosen for its own background. This gives the same one for the wallpaper: charging green, saving yellow, low red.
    static string? Tint(uint colour)
    {
        int r = (int)(colour >> 16 & 0xFF), g = (int)(colour >> 8 & 0xFF), b = (int)(colour & 0xFF);
        return Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) < 24 ? null : g > r ? "GoodText" : g > r / 2 ? "CautionText" : "CriticalText";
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
        int side = (int)(280 * Scale);
        weather.RequestedTheme = IsLight(0, side) ? ElementTheme.Light : ElementTheme.Dark;
        right.RequestedTheme = IsLight(ScreenWidth - side, side) ? ElementTheme.Light : ElementTheme.Dark;
    }

    unsafe bool IsLight(int left, int width)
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
        return Enumerable.Range(0, 16).Average(i => (0.114 * bits[i * 4] + 0.587 * bits[i * 4 + 1] + 0.299 * bits[i * 4 + 2]) / 255) > 0.55;
    }

    /// The region's own day and month order, without the year.
    public static string DayMonth(string pattern) => Regex.Replace(Regex.Replace(Regex.Replace(pattern, "[^dM]*y+[^dM]*", ""), "d+", "dd"), "M+", "MM");

    /// The region's own time, without AM and PM.
    public static string HourMinute(string pattern) => pattern.Replace("tt", "").Trim();
}

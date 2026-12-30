using System.Numerics;
using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.Storage.Xps;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace FloatingDesktop;

/// Weather on the left; the apps' icons, the status icons and the time on the right, straight on the wallpaper.
partial class TopBar : Bar
{
    public const double Height = 32; // as on a MacBook
    const double Space = 9; // on both sides of everything, which makes the same 18 between any two icons
    const double Above = 4; // and below: how much smaller a button's plate is than the bar. The mouse can still go all the way to the edge of the screen.

    readonly Grid root;
    readonly SystemBackdropElement glass;
    readonly TaskbarAcrylic acrylic = new();
    readonly Border line = new() { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Style = (Style)App.Current.Resources["BarLine"] };
    readonly Preview preview;
    readonly Button weather, status, time, bell, own;
    readonly StackPanel right, icons = new() { Orientation = Orientation.Horizontal };
    readonly Row row = new(); // what the user can put in another order
    readonly Border dot = new() { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, -3, 11), Visibility = Visibility.Collapsed, Style = (Style)App.Current.Resources["NewsDot"] };
    readonly Image picture = new() { Width = 18, Height = 18 };
    readonly TextBlock degrees = Words(FontWeights.Medium), sky = Words(FontWeights.Normal), clock = Words(FontWeights.Medium);
    readonly Dictionary<Tray.Item, (Button Button, byte[] Drawn, ElementTheme Theme)> apps = [];
    readonly Dictionary<string, Button> others = []; // the keyboard language, a microphone in use, ...
    readonly SolidColorBrush cutOut = new(); // the wallpaper's colour, for the letters on the keyboard badge
    string shownPicture = "", shownIcons = "", shownOthers = "";
    int ticks;
    bool light;

    public TopBar(Preview preview) : base("Top bar", PInvoke.ABE_TOP, Height)
    {
        this.preview = preview;
        degrees.Margin = new Thickness(6, 0, 7, 1);
        weather = Part("Weather", new StackPanel { Orientation = Orientation.Horizontal, Children = { picture, degrees, sky } }, () => Toggle(Panels.Kind.Widgets, () => _ = Taskbar.Press(Taskbar.Widgets)), new(Dock.Gap - Space, Above, 0, Above));
        weather.HorizontalAlignment = HorizontalAlignment.Left;
        weather.Visibility = Visibility.Collapsed;

        status = Part("Quick settings", icons, () => Toggle(Panels.Kind.Quick, Panels.OpenQuick));
        ((Border)status.Content).Padding = default; // every icon in it brings its own
        status.PointerWheelChanged += (_, e) => App.Press(e.GetCurrentPoint(status).Properties.MouseWheelDelta > 0 ? VIRTUAL_KEY.VK_VOLUME_UP : VIRTUAL_KEY.VK_VOLUME_DOWN); // as on the taskbar
        void Notices() => Toggle(Panels.Kind.Notices, Panels.OpenNotices);
        // The words end 12 from the edge of the screen, exactly above the dock's edge.
        time = Part("Calendar and notifications", clock, Notices, new(0, Above, Dock.Gap - Space, Above));
        bell = Part("Notifications", Symbol("\uEA8F"), Notices);
        bell.Visibility = Visibility.Collapsed;
        own = Part("Floating Desktop", new Grid { Children = { Symbol("\uE90E"), dot } }, OpenSettings);
        foreach (var (part, name) in new[] { (own, "own"), (status, "status") }) Movable(part, name);
        Sort();

        right = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var part in new FrameworkElement[] { row, bell, time }) { right.Children.Add(part); part.SizeChanged += (_, _) => Fit(); }
        weather.SizeChanged += (_, _) => Fit();
        right.LayoutUpdated += (_, _) => { foreach (var (item, app) in apps) item.Place = PlaceOf(app.Button); };
        right.ActualThemeChanged += (_, _) => ShowTray();
        glass = new() { SystemBackdrop = acrylic };
        root = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { glass, line, Shade(weather), weather, Shade(right), right } };
        root.RightTapped += (_, e) => Menu(root, e.GetPosition(root));
        root.PointerEntered += (_, _) => Panels.Prepare();
        Pressable(root);
        Content = root;
        Typography.SetNumeralAlignment(clock, FontNumeralAlignment.Tabular); // or the icons would move a little every time the minute changes
        Panels.Changed += (kind, open) =>
        {
            foreach (var part in kind switch { Panels.Kind.Quick => [status], Panels.Kind.Notices => new[] { time, bell }, Panels.Kind.Widgets => [weather], _ => [] }) Hold(part, open);
        };
        OnChoices();
    }

    /// A soft shadow under all of it, as Windows gives the words under the icons on the desktop, for where the wallpaper has light and dark patches.
    static Border Shade(FrameworkElement of)
    {
        var visual = ElementCompositionPreview.GetElementVisual(of);
        var make = visual.Compositor;
        var picture = make.CreateVisualSurface();
        picture.SourceVisual = visual;
        var shadow = make.CreateDropShadow();
        (shadow.BlurRadius, shadow.Mask) = (10, make.CreateSurfaceBrush(picture));
        var sprite = make.CreateSpriteVisual();
        sprite.Shadow = shadow;
        var shade = new Border { HorizontalAlignment = of.HorizontalAlignment, IsHitTestVisible = false };
        ElementCompositionPreview.SetElementChildVisual(shade, sprite);
        of.SizeChanged += (_, e) =>
        {
            shade.Width = e.NewSize.Width;
            sprite.Size = picture.SourceSize = new((float)e.NewSize.Width, (float)e.NewSize.Height);
        };
        void Colour() => (shadow.Color, shadow.Opacity) = of.ActualTheme == ElementTheme.Dark ? (Microsoft.UI.Colors.Black, 0.55f) : (Microsoft.UI.Colors.White, 0.45f);
        of.ActualThemeChanged += (_, _) => Colour();
        Colour();
        return shade;
    }

    static TextBlock Words(Windows.UI.Text.FontWeight weight) => new() { FontFamily = Fonts.Text, FontSize = 13, FontWeight = weight, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 1) /* capitals exactly level with the icons */ };

    static TextBlock Symbol(string symbol) => new()
    {
        Text = symbol, FontFamily = Fonts.IsBattery(symbol) && Fonts.Battery is { } battery ? battery : Fonts.Symbols, FontSize = Fonts.IsLow(symbol) ? 16 : 14,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false,
    };

    /// inset: how much smaller the plate behind it is than what the mouse can click.
    Button Part(string name, FrameworkElement content, Action click, Thickness? inset = null)
    {
        var around = inset ?? new(0, Above, 0, Above);
        // The plate behind a button is the button's own background, so the content brings the space around it.
        var button = new Button { Content = new Border { Padding = new Thickness(Space, 0, Space, 0), Margin = around, CornerRadius = new CornerRadius(4), Child = content }, Height = Height, Padding = around, CornerRadius = new CornerRadius(4), Style = (Style)App.Current.Resources["TaskbarButton"] };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => { preview.Close(); if (!dragging) click(); };
        button.PointerEntered += (_, _) => { if (button != status && !dragging) preview.Hover(new(button, button.Tag as string ?? name, [], "", CentreOf(button), Below: true)); };
        button.PointerExited += (_, _) => preview.Leave();
        return button;
    }

    static void Toggle(Panels.Kind kind, Action open) { if (!Panels.WasOpen(kind)) open(); }

    /// The plate behind a button stays as long as what it opened.
    static void Hold(Button part, bool on) => ((Border)part.Content).Style = on ? (Style)App.Current.Resources["HeldPlate"] : null;

    protected override RECT Body => new(0, 0, ScreenWidth, Panels.BarBottom);

    protected override void OnAway(bool away) => PInvoke.SetWindowRgn(Handle, away ? PInvoke.CreateRectRgn(0, 0, 0, 0) : default, true);

    protected override void OnPlaced(RECT where)
    {
        Panels.BarBottom = where.bottom;
        if (root != null) OnWallpaper();
    }

    public void Tick()
    {
        var choices = Settings.Now;
        var now = DateTime.Now;
        string text = now.ToString((choices.ClockShowsDate ? "ddd d MMM  " : "") + (choices.ClockHas12Hours ? "h:mm" : "HH:mm") + (choices.ClockShowsSeconds ? ":ss" : "") + (choices.ClockHas12Hours ? " tt" : ""));
        if (clock.Text != text) clock.Text = text;
        time.Tag = now.ToString("D");
        if (ticks++ % 10 == 1) OnWallpaper(); // a slide show changes it without a word
        if (ticks % 3600 == 20) ShowNews();
    }

    /// The user changed something in the app's panel, or Windows went from light to dark.
    public void OnChoices()
    {
        light = App.Light;
        acrylic.Light = light;
        glass.Visibility = line.Visibility = Settings.Now.BarIsBlurred ? Visibility.Visible : Visibility.Collapsed;
        root.RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark;
        if (shownPicture != "") weather.Visibility = Settings.Now.BarShowsWeather ? Visibility.Visible : Visibility.Collapsed;
        SetHiding(Settings.Now.BarHides);
        ticks = 0; // another look at the wallpaper in two seconds, because Windows fades to a new one
        Tick();
        OnWallpaper();
    }

    protected override bool Busy => base.Busy || dragging || Panels.IsOpen(Panels.Kind.Quick) || Panels.IsOpen(Panels.Kind.Notices);

    public void Show(Taskbar.Contents contents)
    {
        if (Weather.Read(contents.Weather) is var (temperature, words)) ShowWeather(temperature, words);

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
                cell.PointerEntered += (_, _) => { if (!dragging) preview.Hover(new(cell, label, [], "", CentreOf(cell), Below: true)); }; // each icon has its own label, as on the taskbar
                icons.Children.Add(cell);
            }
        }
        if (All(single) != shownOthers && !dragging)
        {
            shownOthers = All(single);
            foreach (string gone in others.Keys.Except(single.Select(NameOf)).ToList())
            {
                row.Children.Remove(others[gone]);
                others.Remove(gone);
            }
            foreach (var icon in single)
            {
                bool keyboard = NameOf(icon) == Language;
                if (!others.TryGetValue(NameOf(icon), out var button))
                {
                    others[NameOf(icon)] = button = Part(icon.Name, new Grid(), () => { });
                    button.Click += (_, _) => { if (!dragging) { if (keyboard) OpenKeyboards(button); else _ = Taskbar.Press((string)button.DataContext); } };
                    Movable(button, NameOf(icon));
                }
                button.DataContext = icon.Name;
                button.Tag = keyboard ? icon.Name["Tray Input Indicator ".Length..].Split("\n\n")[0] : icon.Name;
                AutomationProperties.SetName(button, (string)button.Tag);
                ((Border)button.Content).Child = IsSymbol(icon.Text[0]) ? Symbol(icon.Text[^1]) : Badge(Letters(icon.Text));
            }
            Sort();
        }
    }

    const string Language = "language";
    static string NameOf(Taskbar.StatusIcon icon) => icon.Name.StartsWith("Tray Input Indicator ") ? Language : icon.Text[0];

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
        MinWidth = 21, Height = 15, CornerRadius = new CornerRadius(4.5), Padding = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, Style = (Style)App.Current.Resources["Badge"],
        Child = new TextBlock { Text = letters, FontFamily = Fonts.Text, FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = cutOut, IsTextScaleFactorEnabled = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, letters[0] is >= '\u0590' and < '\u0800' ? -3 : -1, 0, 0) /* Arabic letters reach further down */ },
    };

    /// "ENG" is "A" and "FRA" is "FR", as on a Mac. Two keyboards for one language ("ENG" above "UK") show the country, and other scripts keep their own sign.
    public static string Letters(string[] text)
    {
        if (text.Length > 1 && text[1].Length < 4) return text[1];
        bool Is(string name) => name.Equals(text[0], StringComparison.OrdinalIgnoreCase);
        return System.Globalization.CultureInfo.GetCultures(System.Globalization.CultureTypes.NeutralCultures).FirstOrDefault(language => Is(language.ThreeLetterISOLanguageName) || Is(language.ThreeLetterWindowsLanguageName)) is { } known ? Keyboards.Sign(known) : text[0];
    }

    /// The icons that apps put near the clock.
    public void ShowTray()
    {
        if (dragging) return;
        var items = Tray.Items;
        bool changed = false;
        foreach (var gone in apps.Keys.Except(items).ToList())
        {
            row.Children.Remove(apps[gone].Button);
            if (preview.For?.Owner == apps[gone].Button) preview.Close();
            changed = apps.Remove(gone);
        }
        foreach (var item in items)
        {
            if (!apps.TryGetValue(item, out var app))
            {
                app = (NewButton(item), [], default);
                Movable(app.Button, item.Name);
                changed = true;
            }
            if (app.Button.Tag as string != item.Tip) { app.Button.Tag = item.Tip; AutomationProperties.SetName(app.Button, item.Tip); }
            if (app.Drawn != item.Pixels || app.Theme != right.ActualTheme)
            {
                (app.Drawn, app.Theme) = (item.Pixels, right.ActualTheme);
                ((Image)((Border)app.Button.Content).Child).Source = Apps.Picture(Tray.IsSymbol(item.Pixels) ? Tray.Coloured(item.Pixels, app.Theme == ElementTheme.Light) : item.Pixels, item.Width, item.Height);
            }
            apps[item] = app;
        }
        if (changed) Sort();
        Fit();
    }

    Button NewButton(Tray.Item item)
    {
        long last = 0;
        void Tell(params uint[] events) => Tray.Tell(item, events);
        var button = Part(item.Tip, new Image { Width = 16, Height = 16 }, () =>
        {
            if (Panels.WasOpen(item)) return;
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
        var icons = row.Order.Where(part => apps.Values.Any(app => app.Button == part)).ToList();
        double room = root.ActualWidth - weather.ActualWidth - right.Children.Cast<FrameworkElement>().Sum(part => part.ActualWidth) + icons.Sum(icon => icon.ActualWidth) - 40;
        int most = (int)(room / (16 + 2 * Space));
        for (int i = 0; i < icons.Count; i++) icons[i].Visibility = icons.Count - i <= most ? Visibility.Visible : Visibility.Collapsed;
    }

    /// The user's own order. Without one: the apps' icons, the newest on the left, this app's, the others, and the status icons.
    void Sort()
    {
        var all = Tray.Items.Reverse().Where(apps.ContainsKey).Select(item => apps[item].Button).Append(own).Concat(others.Values).Append(status);
        if (Settings.Now.BarOrder is { } order) all = all.OrderBy(part => order.IndexOf(part.Name) is var at and >= 0 ? at : others.ContainsValue(part) ? order.IndexOf(status.Name) - 0.5 : -1); // a new one goes on the left
        row.Order = [.. all];
        if (apps.Values.Any(app => Settings.Now.BarOrder?.Contains(app.Button.Name) != true)) Remember(); // or two apps would change places whenever the other one is quicker to start
        row.InvalidateMeasure();
    }

    void Remember()
    {
        var gone = Settings.Now.BarOrder?.TakeLast(100).ToList(); // some apps give their icon another number every time
        Settings.Now.BarOrder = Dock.Ordered(gone, [.. row.Order.Select(one => one.Name)]);
        Settings.Now.Save(quietly: true);
    }

    bool dragging;

    /// It can be dragged to another place in the bar. The others make room while it moves.
    void Movable(Button part, string name)
    {
        part.Name = name;
        row.Children.Add(part);
        ElementCompositionPreview.SetIsTranslationEnabled(part, true);
        var visual = ElementCompositionPreview.GetElementVisual(part);
        double grip = 0;
        bool held = false;
        void On(RoutedEvent what, Action<PointerRoutedEventArgs> act) => part.AddHandler(what, new PointerEventHandler((_, e) => act(e)), true); // a button keeps these for itself otherwise
        double X(PointerRoutedEventArgs e) => e.GetCurrentPoint(row).Position.X;
        On(UIElement.PointerPressedEvent, e => { if (!dragging && e.GetCurrentPoint(part).Properties.IsLeftButtonPressed) (held, grip) = (true, X(e) - part.ActualOffset.X); });
        On(UIElement.PointerMovedEvent, e =>
        {
            if (!held) return;
            double x = X(e) - grip;
            if (!dragging)
            {
                if (Math.Abs(x - part.ActualOffset.X) < 5) return;
                dragging = true;
                preview.Close();
                Canvas.SetZIndex(part, 1);
                Hold(part, true);
                foreach (var other in row.Order.Where(other => other != part)) Motion.Glide(ElementCompositionPreview.GetElementVisual(other), 333, 0, Motion.Stop);
            }
            x = Math.Clamp(x, 0, row.ActualWidth - part.ActualWidth);
            for (int at = row.Order.IndexOf(part); row.Swap(at, x, part.ActualWidth) is { } to; at = to) row.UpdateLayout();
            visual.Properties.InsertVector3("Translation", new((float)(x - part.ActualOffset.X), 0, 0));
        });
        foreach (var let in new[] { UIElement.PointerReleasedEvent, UIElement.PointerCanceledEvent, UIElement.PointerCaptureLostEvent }) On(let, _ =>
        {
            if (!held) return;
            held = false;
            if (!dragging) return;
            Remember();
            Drop(part);
        });
    }

    async void Drop(Button part)
    {
        var visual = ElementCompositionPreview.GetElementVisual(part);
        var home = visual.Compositor.CreateScalarKeyFrameAnimation();
        home.InsertKeyFrame(1, 0, visual.Compositor.CreateCubicBezierEasingFunction(Motion.Stop.A, Motion.Stop.B));
        home.Duration = Motion.Time(200);
        visual.StartAnimation("Translation.X", home);
        Hold(part, false);
        await Task.Delay(Motion.Time(350));
        Canvas.SetZIndex(part, 0);
        foreach (var other in row.Order) ElementCompositionPreview.GetElementVisual(other).ImplicitAnimations = null;
        dragging = false;
        ShowTray(); // what changed meanwhile
    }

    /// Under a button, with that button's plate, and gone when the mouse goes down on the same button again.
    void OpenBelow(FlyoutBase what, Button under)
    {
        if (Panels.WasOpen(under)) return;
        what.Opening += (_, _) => Hold(under, true);
        what.Closed += (_, _) => Hold(under, false);
        Show(what, under);
    }

    void OpenKeyboards(Button under)
    {
        string now = ((string)under.DataContext)["Tray Input Indicator ".Length..];
        var all = Keyboards.All();
        var menu = new MenuFlyout();
        foreach (var keyboard in all)
        {
            bool twins = all.Count(other => other.Language == keyboard.Language) > 1;
            bool active = now.StartsWith(keyboard.Language) && (!twins || now.Contains(keyboard.Keys));
            var item = new ToggleMenuFlyoutItem { Text = twins ? $"{keyboard.Language}, {keyboard.Keys}" : keyboard.Language, IsChecked = active, Icon = new FontIcon { Glyph = keyboard.Sign, FontFamily = Fonts.Text, FontWeight = FontWeights.SemiBold } };
            item.Click += (_, _) => keyboard.Use();
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Emoji and symbols", "\uE76E", () => After(menu, () => App.Press(VIRTUAL_KEY.VK_LWIN, VIRTUAL_KEY.VK_OEM_PERIOD))));
        menu.Items.Add(Item("Keyboard settings", "\uE713", () => Open("ms-settings:regionlanguage")));
        OpenBelow(menu, under);
    }

    public void OpenSettings()
    {
        OpenBelow(new Flyout { Content = new SettingsPanel() }, own);
        ShowNews();
    }

    /// A dot on the app's icon when there is a new version.
    async void ShowNews()
    {
        await Update.Check(now: false);
        dot.Visibility = Update.Found == null ? Visibility.Collapsed : Visibility.Visible;
        own.Tag = Update.Found == null ? null : $"Floating Desktop {Update.Found} is here";
    }

    async void ShowWeather(string temperature, string words)
    {
        (degrees.Text, sky.Text) = (temperature, words);
        // ponytail: night from the clock, not the real sunset; good enough to choose between a sun and a moon.
        string wanted = Weather.Picture(words, DateTime.Now.Hour is < 7 or >= 19);
        if (wanted == shownPicture) return;
        weather.Visibility = Settings.Now.BarShowsWeather ? Visibility.Visible : Visibility.Collapsed;
        shownPicture = wanted;
        if (await Weather.Load(wanted) is { } drawing) picture.Source = drawing; else shownPicture = "";
    }

    /// Dark words on a light wallpaper, white ones on a dark one, for each side by itself. On glass they go with Windows' own light or dark mode.
    public async void OnWallpaper()
    {
        if (!AppWindow.IsVisible) return;
        double wide = ScreenWidth / Scale;
        int left = (int)(Math.Max(140, weather.ActualWidth) / wide * Samples) + 1, side = (int)(Math.Max(280, right.ActualWidth) / wide * Samples) + 1;
        int height = (int)(Height * Scale);
        var colours = Settings.Now.BarIsBlurred ? null : await Task.Run(() => Wallpaper(ScreenWidth, height)); // it asks another program
        var glass = light ? Windows.UI.Color.FromArgb(255, 243, 243, 243) : Windows.UI.Color.FromArgb(255, 32, 32, 32);
        ElementTheme Theme(Windows.UI.Color behind, ElementTheme now) => Brightness(behind) > (now == ElementTheme.Light ? 0.5 : 0.58) ? ElementTheme.Light : ElementTheme.Dark; // it takes a clear difference to change
        weather.RequestedTheme = Theme(colours == null ? glass : Average(colours[..left]), weather.RequestedTheme);
        var colour = colours == null ? glass : Average(colours[^side..]);
        right.RequestedTheme = Theme(colour, right.RequestedTheme);
        double dim = right.RequestedTheme == ElementTheme.Light ? 1 : Math.Min(1, 0.35 / Math.Max(0.01, Brightness(colour))); // easy to read on the white plate
        cutOut.Color = Windows.UI.Color.FromArgb(255, (byte)(colour.R * dim), (byte)(colour.G * dim), (byte)(colour.B * dim));
    }

    static double Brightness(Windows.UI.Color colour) => (0.299 * colour.R + 0.587 * colour.G + 0.114 * colour.B) / 255;

    static Windows.UI.Color Average(Windows.UI.Color[] colours) => Windows.UI.Color.FromArgb(255, (byte)colours.Average(one => one.R), (byte)colours.Average(one => one.G), (byte)colours.Average(one => one.B));

    const int Samples = 64;

    /// The wallpaper behind the bar, from left to right, as the desktop's own window draws it: without the bar's words and without other windows. Null if it can't be read.
    static unsafe Windows.UI.Color[]? Wallpaper(int width, int height)
    {
        var screen = PInvoke.GetDC(default);
        HDC whole = PInvoke.CreateCompatibleDC(screen), small = PInvoke.CreateCompatibleDC(screen);
        HBITMAP strip = PInvoke.CreateCompatibleBitmap(screen, width, height), tiny = PInvoke.CreateCompatibleBitmap(screen, Samples, 1);
        HGDIOBJ before = PInvoke.SelectObject(whole, new HGDIOBJ(strip.Value)), beforeSmall = PInvoke.SelectObject(small, new HGDIOBJ(tiny.Value));
        const uint everything = 2; // PW_RENDERFULLCONTENT
        bool drawn = PInvoke.PrintWindow(PInvoke.GetShellWindow(), whole, (PRINT_WINDOW_FLAGS)everything);
        PInvoke.SetStretchBltMode(small, STRETCH_BLT_MODE.HALFTONE);
        PInvoke.StretchBlt(small, 0, 0, Samples, 1, whole, 0, 0, width, height, ROP_CODE.SRCCOPY);
        PInvoke.SelectObject(small, beforeSmall);
        PInvoke.SelectObject(whole, before);
        var info = new BITMAPINFO { bmiHeader = { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = Samples, biHeight = -1, biPlanes = 1, biBitCount = 32 } };
        var bits = new byte[Samples * 4];
        fixed (byte* first = bits) PInvoke.GetDIBits(small, tiny, 0, 1, first, &info, DIB_USAGE.DIB_RGB_COLORS);
        foreach (var picture in new[] { strip, tiny }) PInvoke.DeleteObject(new HGDIOBJ(picture.Value));
        foreach (var memory in new[] { whole, small }) PInvoke.DeleteDC(memory);
        PInvoke.ReleaseDC(default, screen);
        return drawn ? [.. Enumerable.Range(0, Samples).Select(i => Windows.UI.Color.FromArgb(255, bits[i * 4 + 2], bits[i * 4 + 1], bits[i * 4]))] : null;
    }
}

/// Things next to each other, in an order that can change while one of them is dragged.
partial class Row : Panel
{
    public List<FrameworkElement> Order = [];

    protected override Size MeasureOverride(Size room)
    {
        double width = 0;
        foreach (var part in Order)
        {
            part.Measure(new(double.PositiveInfinity, room.Height));
            width += part.DesiredSize.Width;
        }
        return new(width, TopBar.Height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        double x = 0;
        foreach (var part in Order)
        {
            part.Arrange(new(x, 0, part.DesiredSize.Width, size.Height));
            x += part.DesiredSize.Width;
        }
        return size;
    }

    /// Something of this width is dragged to x. When it covers more than half of a neighbour, they change places. Returns its new place.
    public int? Swap(int at, double x, double width)
    {
        int? to = null;
        if (at > 0 && Order[at - 1] is var left && x < left.ActualOffset.X + left.ActualWidth / 2) to = at - 1;
        else if (at < Order.Count - 1 && Order[at + 1] is var next && x + width > next.ActualOffset.X + next.ActualWidth / 2) to = at + 1;
        if (to is not { } other) return null;
        (Order[at], Order[other]) = (Order[other], Order[at]);
        InvalidateArrange();
        return to;
    }
}

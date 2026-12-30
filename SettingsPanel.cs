using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;

namespace FloatingDesktop;

/// What opens from the app's own icon in the top bar.
partial class SettingsPanel : StackPanel
{
    static Settings Now => Settings.Now;
    readonly Button update = new() { Content = "Check for updates", MinWidth = 128 };
    readonly TextBlock news;
    readonly ProgressBar progress = new() { Visibility = Visibility.Collapsed, Maximum = 1, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 12, 0) };

    public SettingsPanel()
    {
        Width = 328;
        Spacing = 4;

        var size = new Slider { Minimum = Dock.Smallest, Maximum = Dock.Largest, StepFrequency = 0.05, Value = Now.DockSize, Width = 150, ThumbToolTipValueConverter = new Percent(), Margin = new Thickness(0, 0, 0, -4) };
        size.ValueChanged += (_, e) => { Now.DockSize = Math.Abs(e.NewValue - 1) < 0.03 ? 1 : e.NewValue; Now.Save(); };
        var only = Row("Only when a window is in the way", Switch(() => Now.DockHidesOnlyForWindows, on => Now.DockHidesOnlyForWindows = on), inner: true);
        only.Visibility = Now.DockHides ? Visibility.Visible : Visibility.Collapsed;
        Group("Dock",
            Row("Size", size),
            Row("Magnification", Switch(() => Now.DockMagnifies, on => Now.DockMagnifies = on)),
            Row("Full width", Switch(() => Now.DockIsWide, on => Now.DockIsWide = on)),
            Row("Hide automatically", Switch(() => Now.DockHides, on => { Now.DockHides = on; only.Visibility = on ? Visibility.Visible : Visibility.Collapsed; })),
            only,
            Row("Hide in full-screen apps", Switch(() => Now.DockHidesForFullScreen, on => Now.DockHidesForFullScreen = on)));
        Group("Top bar",
            Row("Blurred background", Switch(() => Now.BarIsBlurred, on => Now.BarIsBlurred = on)),
            Row("Hide automatically", Switch(() => Now.BarHides, on => Now.BarHides = on)),
            Row("Weather", Switch(() => Now.BarShowsWeather, on => Now.BarShowsWeather = on)),
            Row("Date", Switch(() => Now.ClockShowsDate, on => Now.ClockShowsDate = on)),
            Row("Seconds", Switch(() => Now.ClockShowsSeconds, on => Now.ClockShowsSeconds = on)),
            Row("12-hour clock", Switch(() => Now.ClockHas12Hours, on => Now.ClockHas12Hours = on)));

        news = Words("");
        var quit = new Button { Content = "Quit" };
        quit.Click += (_, _) => App.Current.Quit();
        update.Click += (_, _) => { if (Update.Found == null) Look(now: true); else Install(); };
        var about = Row(news, update);
        Group("Floating Desktop",
            Row("Start with Windows", Switch(() => Settings.StartsWithWindows, on => Settings.StartsWithWindows = on)),
            new Grid { Children = { about, progress } },
            Row(Words("Back to the Windows taskbar"), quit));
        Say($"Version {Update.Current.ToString(3)}");
        Look(now: false);
    }

    void Say(string text) => news.Text = text;

    /// Asks GitHub whether there is a newer version.
    async void Look(bool now)
    {
        if (now) { update.IsEnabled = false; Say("Checking…"); }
        bool known = await Update.Check(now);
        update.IsEnabled = true;
        if (Update.Found is { } version)
        {
            Say($"Version {version} is here");
            (update.Content, update.Style) = ("Update", (Style)App.Current.Resources["AccentButtonStyle"]);
        }
        else if (now) Say(known ? $"{Update.Current.ToString(3)} is the newest" : "GitHub can't be reached");
    }

    async void Install()
    {
        (update.IsEnabled, progress.Visibility) = (false, Visibility.Visible);
        Say("Downloading…");
        try
        {
            await Update.Install(part => progress.Value = part);
            Say("Starting again…");
            App.Current.Quit(startAgain: true);
        }
        catch (Exception problem) when (problem is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            (update.IsEnabled, progress.Visibility) = (true, Visibility.Collapsed);
            Say("That didn't work. The new version is on the page that just opened.");
            _ = Windows.System.Launcher.LaunchUriAsync(new Uri(Update.Page));
        }
    }

    static TextBlock Words(string text) => new() { Text = text, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };

    void Group(string name, params FrameworkElement[] rows)
    {
        Children.Add(new TextBlock { Text = name, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, Children.Count == 0 ? 0 : 12, 0, 4) });
        var list = new StackPanel();
        foreach (var row in rows)
        {
            foreach (var control in ((Grid)row).Children.OfType<Control>()) AutomationProperties.SetHelpText(control, name); // two of them have the same name
            list.Children.Add(row);
        }
        Children.Add(new Border { Child = list, CornerRadius = new CornerRadius(6), Style = (Style)App.Current.Resources["Card"] });
    }

    static Grid Row(string text, FrameworkElement control, bool inner = false)
    {
        AutomationProperties.SetName(control, text);
        var row = Row(Words(text), control);
        if (inner) row.Padding = new Thickness(28, 0, 12, 0);
        return row;
    }

    static Grid Row(TextBlock text, FrameworkElement control)
    {
        control.HorizontalAlignment = HorizontalAlignment.Right;
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        return new() { MinHeight = 40, Padding = new Thickness(12, 0, 12, 0), ColumnSpacing = 12, ColumnDefinitions = { new(), new() { Width = GridLength.Auto } }, Children = { text, control } };
    }

    static ToggleSwitch Switch(Func<bool> get, Action<bool> set)
    {
        var toggle = new ToggleSwitch { IsOn = get(), OnContent = null, OffContent = null, MinWidth = 0, Margin = new Thickness(0, 0, -12, 0) };
        toggle.Toggled += (_, _) => { set(toggle.IsOn); Now.Save(); };
        return toggle;
    }

    partial class Percent : IValueConverter
    {
        public object Convert(object value, Type type, object parameter, string language) => $"{Math.Round((double)value * 100)} %";
        public object ConvertBack(object value, Type type, object parameter, string language) => throw new NotSupportedException();
    }
}

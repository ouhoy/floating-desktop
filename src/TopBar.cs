using System;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Power = System.Windows.Forms.SystemInformation;

class TopBar : Bar
{
    readonly TextBlock network = Glyph(), sound = Glyph(), battery = Glyph(), clock = new TextBlock { FontWeight = FontWeights.SemiBold };
    readonly Weather weather = new Weather();
    int ticks;

    static TextBlock Glyph()
    {
        return new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 17, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    }

    public TopBar() : base("Top bar", 1, 44)
    {
        const string hover = "#30FFFFFF";
        var status = new StackPanel { Orientation = Orientation.Horizontal, Children = { network, sound, battery } };
        var left = Program.Button("Weather", weather, hover, PlacementMode.Bottom, () => { if (weather.HasCity) Native.PressWindows((byte)'W'); else weather.AskCity(); });
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Children =
            {
                Program.Button("Quick settings", status, hover, PlacementMode.Bottom, () => Native.PressWindows((byte)'A')),
                Program.Button("Calendar and notifications", clock, hover, PlacementMode.Bottom, () => Native.PressWindows((byte)'N')),
            },
        };
        foreach (Button button in new[] { left }.Concat(right.Children.Cast<Button>())) { button.Padding = new Thickness(8, 0, 8, 0); button.Height = 34; }
        left.HorizontalAlignment = HorizontalAlignment.Left;
        Content = new Grid { Margin = new Thickness(10, 4, 8, 0), Children = { left, right } };

        ContextMenu.Items.Add(Program.Item("Change the weather city…", weather.AskCity));
        ContextMenu.Items.Add(Program.QuitItem());

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += delegate { Update(); };
        timer.Start();
        ContentRendered += delegate { Update(); };
    }

    protected override void OnReturn() { ticks = 0; }

    void Update()
    {
        var culture = CultureInfo.CurrentCulture;
        clock.Text = DateTime.Now.ToString("ddd " + DayMonth(culture.DateTimeFormat.ShortDatePattern) + "'  'H:mm", culture);
        network.Text = Network().ToString();
        float volume = Native.Volume();
        sound.Visibility = volume < 0 ? Visibility.Collapsed : Visibility.Visible;
        sound.Text = Speaker(volume).ToString();
        var power = Power.PowerStatus;
        battery.Visibility = power.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) ? Visibility.Collapsed : Visibility.Visible;
        battery.Text = Battery((int)Math.Round(power.BatteryLifePercent * 100), power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online).ToString();
        if (IsVisible && ticks++ % 20 == 0) Foreground = clock.Foreground = weather.Text.Foreground = network.Foreground = sound.Foreground = battery.Foreground = Readable();
    }

    /// Dark text on a light wallpaper, white text on a dark one.
    Brush Readable()
    {
        int width = Native.GetSystemMetrics(0), height = (int)(ActualHeight * PixelScale);
        using (var strip = new System.Drawing.Bitmap(width, height))
        using (var small = new System.Drawing.Bitmap(16, 1))
        {
            try { using (var g = System.Drawing.Graphics.FromImage(strip)) g.CopyFromScreen(0, 0, 0, 0, strip.Size); }
            catch (System.ComponentModel.Win32Exception) { return Foreground; } // locked screen
            using (var g = System.Drawing.Graphics.FromImage(small)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear; g.DrawImage(strip, 0, 0, 16, 1); }
            double light = Enumerable.Range(0, 16).Average(x => small.GetPixel(x, 0).GetBrightness());
            return light > 0.5 ? new SolidColorBrush(Color.FromRgb(0x1B, 0x1F, 0x27)) : Brushes.White;
        }
    }

    /// The region's own day and month order, without the year.
    public static string DayMonth(string pattern)
    {
        string text = Regex.Replace(pattern, "[^dM]*y+[^dM]*", "");
        return Regex.Replace(Regex.Replace(text, "d+", "dd"), "M+", "MM");
    }

    // ponytail: Wi-Fi always shows full bars; read the real strength from wlanapi if people ask.
    static char Network()
    {
        var up = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0).ToList();
        if (up.Count == 0) return '\uF384';
        return up.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) ? '\uE701' : '\uE839';
    }

    public static char Speaker(float volume)
    {
        return volume <= 0 ? '\uE74F' : volume < 0.34f ? '\uE993' : volume < 0.67f ? '\uE994' : '\uE995';
    }

    public static char Battery(int percent, bool charging)
    {
        int step = Math.Max(0, Math.Min(10, percent / 10));
        if (charging) return step == 10 ? '\uEA93' : step == 9 ? '\uE83E' : (char)(0xE85A + step);
        return step == 10 ? '\uE83F' : (char)(0xE850 + step);
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

/// The weather for a city the person typed, from open-meteo.com. Nothing is sent until they set one.
class Weather : StackPanel
{
    static readonly string CityFile = System.IO.Path.Combine(Program.Folder, "city.txt"); // name, latitude and longitude, one per line

    public readonly TextBlock Text = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    readonly Canvas picture = new Canvas { Width = 28, Height = 28 };
    readonly DispatcherTimer timer = new DispatcherTimer();
    string[] city;

    public bool HasCity { get { return city != null; } }

    public Weather()
    {
        Orientation = Orientation.Horizontal;
        Children.Add(picture);
        Children.Add(Text);
        if (File.Exists(CityFile) && File.ReadAllLines(CityFile).Length == 3) city = File.ReadAllLines(CityFile);
        Text.Text = HasCity ? "" : "Set your city";
        Draw(2, true);
        timer.Tick += delegate { Load(); };
        Dispatcher.BeginInvoke(new Action(Load)); // once the app is running: before that, the reply would land on the wrong thread
    }

    public async void AskCity()
    {
        string name = Microsoft.VisualBasic.Interaction.InputBox("Which city should the weather be for?", "Weather", HasCity ? city[0] : "").Trim();
        if (name == "") return;
        try
        {
            var reply = await Get("https://geocoding-api.open-meteo.com/v1/search?count=1&name=" + Uri.EscapeDataString(name));
            if (!reply.ContainsKey("results")) { MessageBox.Show("No city called “" + name + "” was found.", "Weather"); return; }
            var found = (Dictionary<string, object>)((IList)reply["results"])[0];
            city = new[] { (string)found["name"], Number(found["latitude"]), Number(found["longitude"]) };
            File.WriteAllLines(CityFile, city);
            Load();
        }
        catch (Exception) { MessageBox.Show("The weather service can't be reached. Check the internet connection and try again.", "Weather"); }
    }

    async void Load()
    {
        timer.Stop();
        if (!HasCity) return;
        bool metric = RegionInfo.CurrentRegion.IsMetric;
        try
        {
            var reply = await Get("https://api.open-meteo.com/v1/forecast?current=temperature_2m,weather_code,is_day&latitude=" + city[1] + "&longitude=" + city[2] + (metric ? "" : "&temperature_unit=fahrenheit"));
            var now = (Dictionary<string, object>)reply["current"];
            int code = Convert.ToInt32(now["weather_code"]);
            bool day = Convert.ToInt32(now["is_day"]) == 1;
            string text = Describe(code);
            Text.Text = Math.Round(Convert.ToDouble(now["temperature_2m"])) + (metric ? "°C  " : "°F  ") + (code == 0 && !day ? "Clear" : text);
            ToolTip = city[0];
            Draw(code, day);
            timer.Interval = TimeSpan.FromMinutes(15);
        }
        catch (Exception) // no internet, or a reply that makes no sense: neither may take the desktop down
        {
            if (Text.Text == "") Text.Text = "No weather";
            timer.Interval = TimeSpan.FromMinutes(1);
        }
        timer.Start();
    }

    static async Task<Dictionary<string, object>> Get(string address)
    {
        using (var client = new WebClient { Encoding = Encoding.UTF8 })
            return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(await client.DownloadStringTaskAsync(address));
    }

    static string Number(object value) { return Convert.ToDouble(value).ToString(CultureInfo.InvariantCulture); }

    /// The words for the service's weather codes.
    public static string Describe(int code)
    {
        if (code == 0) return "Sunny";
        if (code == 1) return "Mostly sunny";
        if (code == 2) return "Partly cloudy";
        if (code == 3) return "Cloudy";
        if (code < 50) return "Fog";
        if (code < 60) return "Drizzle";
        if (code < 70) return "Rain";
        if (code < 80) return "Snow";
        if (code < 85) return "Showers";
        if (code < 90) return "Snow showers";
        return "Storm";
    }

    void Draw(int code, bool day)
    {
        picture.Children.Clear();
        double lift = code <= 2 ? 0 : code < 51 ? 5 : 3; // centre the cloud when it is alone
        if (code <= 2)
        {
            var from = day ? Color.FromRgb(0xFF, 0xC8, 0x3D) : Color.FromRgb(0xF4, 0xE7, 0xB0);
            var to = day ? Color.FromRgb(0xF7, 0x82, 0x0C) : Color.FromRgb(0xD9, 0xC2, 0x6A);
            double size = code == 0 ? 24 : 20;
            var disc = new Ellipse { Width = size, Height = size, Fill = new LinearGradientBrush(from, to, 60) };
            Canvas.SetLeft(disc, 2);
            Canvas.SetTop(disc, 2);
            picture.Children.Add(disc);
        }
        if (code >= 1)
            picture.Children.Add(new Path
            {
                Data = Geometry.Parse("M11,25 a5,5 0 0 1 0,-10 a6.5,6.5 0 0 1 12,-1 a5.5,5.5 0 0 1 0,11 Z"),
                Fill = new LinearGradientBrush(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xD5, 0xDF, 0xEC), 90),
                Margin = new Thickness(0, -lift, 0, 0),
            });
        if (code >= 51)
            picture.Children.Add(new Path { Data = Geometry.Parse("M11,23 l-2,5 M17,23 l-2,5 M23,23 l-2,5"), Stroke = new SolidColorBrush(Color.FromRgb(0x3A, 0x96, 0xDD)), StrokeThickness = 2, Margin = new Thickness(0, -lift, 0, 0) });
    }
}

using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace FloatingDesktop;

/// The floating taskbar at the bottom.
partial class Dock : Bar
{
    public const double Gap = 12, Size = 64;

    readonly StackPanel icons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    readonly Grid root;
    readonly TaskbarAcrylic acrylic = new();
    readonly DockButton start = new("Start"), taskView = new("Task view");
    readonly Dictionary<string, DockButton> apps = [];
    readonly Preview preview;
    static readonly uint FromShell = PInvoke.RegisterWindowMessage("SHELLHOOK");
    readonly HashSet<HWND> calling = []; // windows that want attention, until they are in front
    List<Taskbar.AppButton> pinned = [];
    bool light = true;

    public Dock(Preview preview) : base("Dock", PInvoke.ABE_BOTTOM, Size + Gap + 8)
    {
        this.preview = preview;
        icons.ChildrenTransitions = [new AddDeleteThemeTransition(), new RepositionThemeTransition { IsStaggeringEnabled = false }];
        icons.Children.Add(start);
        icons.Children.Add(taskView);
        foreach (var button in new[] { start, taskView }) Watch(button);
        start.Click += (_, _) => { preview.Close(); Panels.FromBottom(CentreOf(start), () => App.Press(VIRTUAL_KEY.VK_LWIN)); };
        start.RightTapped += (_, e) => { e.Handled = true; preview.Close(); Panels.FromBottom(CentreOf(start), () => App.Press(VIRTUAL_KEY.VK_LWIN, VIRTUAL_KEY.VK_X)); };
        taskView.Click += (_, _) => { preview.Close(); App.Press(VIRTUAL_KEY.VK_LWIN, VIRTUAL_KEY.VK_TAB); };

        var corners = new CornerRadius(12);
        var card = new Grid
        {
            Height = Size, Margin = new Thickness(Gap, 0, Gap, Gap), VerticalAlignment = VerticalAlignment.Bottom,
            Children =
            {
                new Border { CornerRadius = corners, Background = new SolidColorBrush(Microsoft.UI.Colors.Gray), Margin = new Thickness(1), Shadow = new ThemeShadow(), Translation = new Vector3(0, 0, 12) },
                new SystemBackdropElement { SystemBackdrop = acrylic, CornerRadius = corners },
                new Border { CornerRadius = corners, BorderThickness = new Thickness(1), Style = (Style)App.Current.Resources["DockEdgeStyle"] },
                icons,
            },
        };
        root = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { card } };
        root.RightTapped += (_, e) => Menu(e.GetPosition(root));
        Content = root;
        PInvoke.RegisterShellHookWindow(Handle);
    }

    protected override nint? OnMessage(uint message, WPARAM w, LPARAM l)
    {
        const uint flash = 0x8006; // HSHELL_FLASH
        if (message == FromShell && w.Value == flash && calling.Add(new HWND(l.Value))) DispatcherQueue.TryEnqueue(Refresh);
        return base.OnMessage(message, w, l);
    }

    protected override void OnPlaced(RECT where)
    {
        Panels.Scale = Scale;
        Panels.DockTop = where.bottom - (int)Math.Round((Size + Gap) * Scale);
        if (icons != null && start.Content != null) Pictures(); // sharp again after the screen's scale changed
    }

    public void SetLight(bool value)
    {
        light = value;
        root.RequestedTheme = value ? ElementTheme.Light : ElementTheme.Dark;
        acrylic.Light = value;
        Pictures();
    }

    void Pictures()
    {
        string end = light ? "" : "Dark";
        start.Draw((DataTemplate)App.Current.Resources["StartPicture" + end]);
        taskView.Draw((DataTemplate)App.Current.Resources["TaskViewPicture" + end]);
        foreach (var app in apps.Values) Draw(app);
    }

    async void Draw(DockButton app)
    {
        int pixels = (int)Math.Round(DockButton.PictureSize * Scale);
        if (await Apps.Icon(app.Id, pixels, light) is { } picture) app.Draw(picture);
    }

    /// The taskbar's own list: pinned apps and open ones, in its order.
    public void Show(List<Taskbar.AppButton> buttons)
    {
        pinned = buttons;
        Refresh();
    }

    public void Refresh()
    {
        if (pinned.Count == 0) return; // not read yet
        var open = new Dictionary<string, (string Id, List<HWND> Windows)>();
        foreach (var window in Apps.Windows())
        {
            if (Apps.Id(window) is not { } id) continue;
            string key = Apps.Key(id);
            if (!open.TryGetValue(key, out var app)) open[key] = app = (id, []);
            app.Windows.Add(window);
        }

        // The taskbar's order first; an app it doesn't show yet goes at the end until it does.
        var order = pinned.Select(button => (Key: Apps.Key(button.Id), button.Id)).Concat(open.Select(app => (app.Key, app.Value.Id))).DistinctBy(app => app.Key).ToList();
        foreach (string key in apps.Keys.Except(order.Select(app => app.Key)).ToList())
        {
            icons.Children.Remove(apps[key]);
            if (preview.For?.Owner == apps[key]) preview.Close();
            apps.Remove(key);
        }

        Panels.StartX = CentreOf(start);
        var front = Apps.Front();
        calling.Remove(front);
        double width = Math.Min(DockButton.CellWidth, (ScreenWidth / Scale - 2 * Gap - 16) / (order.Count + 2));
        start.Width = taskView.Width = width;
        for (int i = 0; i < order.Count; i++)
        {
            var (key, id) = order[i];
            if (!apps.TryGetValue(key, out var button))
            {
                apps[key] = button = NewButton(id);
                Draw(button);
            }
            button.Width = width;
            button.SetWindows(open.TryGetValue(key, out var app) ? app.Windows : [], front, calling);
            int at = icons.Children.IndexOf(button);
            if (at == i + 2) continue;
            if (at >= 0) icons.Children.RemoveAt(at);
            icons.Children.Insert(i + 2, button);
        }
        if (preview.For is { Owner: DockButton owner } shown) preview.Open(shown with { Windows = owner.Windows });
    }

    DockButton NewButton(string id)
    {
        var button = new DockButton(Apps.Name(id)) { Id = id };
        button.Click += (_, _) => Click(button);
        Watch(button);
        button.RightTapped += (_, e) =>
        {
            e.Handled = true;
            preview.Close();
            Panels.FromBottom(CentreOf(button), () => _ = Taskbar.Menu("Appid: " + button.Id), byTaskbar: true);
        };
        button.PointerPressed += (_, e) => { if (e.GetCurrentPoint(button).Properties.IsMiddleButtonPressed) _ = Apps.Launch(button.Id); }; // one more window, like on the taskbar
        return button;
    }

    /// Its name or its windows appear above it while the mouse is there.
    void Watch(DockButton button)
    {
        button.PointerEntered += (_, _) => preview.Hover(new(button, AutomationProperties.GetName(button), button.Windows, button.Id, CentreOf(button), Below: false));
        button.PointerExited += (_, _) => preview.Leave();
    }

    void Click(DockButton button)
    {
        if (button.Windows.Count > 1) { preview.Open(new(button, AutomationProperties.GetName(button), button.Windows, button.Id, CentreOf(button), Below: false)); return; }
        preview.Close();
        if (button.Windows.Count == 0) { button.Bounce(-1); _ = Apps.Launch(button.Id); }
        else if (button.IsFront) { button.Bounce(1); PInvoke.ShowWindow(button.Windows[0], SHOW_WINDOW_CMD.SW_MINIMIZE); }
        else { button.Bounce(-1); Apps.Activate(button.Windows[0]); }
    }

    void Menu(Windows.Foundation.Point at)
    {
        MenuFlyoutItem Item(string text, string symbol, Action click)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = symbol } };
            item.Click += (_, _) => click();
            return item;
        }
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.Top };
        menu.Items.Add(Item("Task Manager", "\uE9D9", () => App.Press(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_SHIFT, VIRTUAL_KEY.VK_ESCAPE)));
        menu.Items.Add(Item("Taskbar settings", "\uE713", () => _ = Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:taskbar"))));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Quit and bring back the taskbar", "\uE7E8", () => App.Current.Quit()));
        var user = PInvoke.GetForegroundWindow();
        menu.Closed += (_, _) => { PInvoke.SetForegroundWindow(user); MayTakeFocus = false; };
        MayTakeFocus = true;
        PInvoke.SetForegroundWindow(Handle); // Windows only closes a menu on an outside click if its owner is in front
        menu.ShowAt(root, new FlyoutShowOptions { Position = new(at.X, Math.Min(at.Y, 8)) });
    }
}

/// One icon in the dock, with the mark under it that says whether the app is open.
partial class DockButton : Button
{
    public const double CellWidth = 60, PictureSize = 32;
    static readonly Duration Quick = TimeSpan.FromMilliseconds(167);

    public string Id = "";
    public List<HWND> Windows { get; private set; } = [];
    public bool IsFront { get; private set; }

    readonly ContentPresenter picture = new() { Width = PictureSize, Height = PictureSize, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
    readonly Border mark = new() { Width = 0, Height = 3, CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 7) };
    readonly Border plate = new() { Margin = new Thickness((CellWidth - 52) / 2, 6, (CellWidth - 52) / 2, 6), CornerRadius = new CornerRadius(6), Opacity = 0, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(167) } };
    readonly Visual visual;

    public DockButton(string name)
    {
        Style = (Style)App.Current.Resources["TaskbarButton"];
        Width = CellWidth;
        Height = Dock.Size;
        Padding = new Thickness((CellWidth - 52) / 2, 6, (CellWidth - 52) / 2, 6);
        Content = new Grid { Children = { plate, picture, mark } };
        AutomationProperties.SetName(this, name);
        mark.Style = (Style)App.Current.Resources["OpenMark"];

        visual = ElementCompositionPreview.GetElementVisual(picture);
        visual.CenterPoint = new Vector3((float)PictureSize / 2, (float)PictureSize / 2, 0);
        ElementCompositionPreview.SetIsTranslationEnabled(picture, true);
        AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => ScaleTo(0.79f)), true);
        foreach (var let in new[] { PointerReleasedEvent, PointerCanceledEvent, PointerCaptureLostEvent, PointerExitedEvent })
            AddHandler(let, new PointerEventHandler((_, _) => ScaleTo(1)), true);
    }

    float scale = 1;

    void ScaleTo(float target)
    {
        if (scale == target) return;
        scale = target;
        var spring = visual.Compositor.CreateSpringVector3Animation();
        spring.FinalValue = new Vector3(target, target, 1);
        spring.DampingRatio = target == 1 ? 0.45f : 1;
        spring.Period = TimeSpan.FromMilliseconds(40);
        visual.StartAnimation("Scale", spring);
    }

    /// A little jump: up (-1) when the app opens, down (1) when it is minimised.
    public void Bounce(int direction)
    {
        var jump = visual.Compositor.CreateScalarKeyFrameAnimation();
        var ease = visual.Compositor.CreateCubicBezierEasingFunction(new(0.3f, 0), new(0.2f, 1));
        jump.InsertKeyFrame(0.3f, 5 * direction, ease);
        jump.InsertKeyFrame(0.65f, -1.5f * direction, ease);
        jump.InsertKeyFrame(1, 0, ease);
        jump.Duration = TimeSpan.FromMilliseconds(420);
        visual.StartAnimation("Translation.Y", jump);
    }

    public void Draw(DataTemplate drawing) => picture.Content = drawing.LoadContent();
    public void Draw(ImageSource source) => picture.Content = new Image { Source = source, Width = PictureSize, Height = PictureSize };

    public void SetWindows(List<HWND> windows, HWND front, HashSet<HWND> calling)
    {
        (Windows, IsFront) = (windows, windows.Contains(front));
        bool calls = windows.Exists(calling.Contains);
        double width = windows.Count == 0 ? 0 : calls ? 32 : IsFront ? 16 : 6;
        mark.Style = (Style)App.Current.Resources[calls ? "CallingMark" : IsFront ? "FrontMark" : "OpenMark"];
        if (calls || IsFront) plate.Style = (Style)App.Current.Resources[calls ? "CallingPlate" : "FrontPlate"];
        plate.Opacity = calls || IsFront ? 1 : 0;
        if (Tag is double shown && shown == width) return;
        Tag = width;
        var grow = new DoubleAnimation { To = width, Duration = Quick, EnableDependentAnimation = true, EasingFunction = new CubicEase() };
        Storyboard.SetTarget(grow, mark);
        Storyboard.SetTargetProperty(grow, "Width");
        new Storyboard { Children = { grow } }.Begin();
    }
}

using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace FloatingDesktop;

/// The taskbar's own movements, measured from films of the real one. A curve is the two middle points of a Bézier curve.
static class Motion
{
    public static readonly (Vector2 A, Vector2 B) Travel = (new(0.55f, 0), new(0, 1)), Stop = (new(0, 0), new(0, 1)), Fall = (new(0.7f, 0), new(1, 0.5f)), Rise = (new(0.215f, 0.61f), new(0.355f, 1)), Both = (new(0.4f, 0), new(0.6f, 1));
    public const double TravelTime = 350;
    static readonly Windows.UI.ViewManagement.UISettings settings = new();

    /// Next to nothing when the user has turned off animation effects in Windows.
    public static TimeSpan Time(double ms) => TimeSpan.FromMilliseconds(settings.AnimationsEnabled ? ms : 1);

    /// A movement up or down: where to be at which part of the time.
    public static void Jump(Visual visual, double ms, double wait, params ((Vector2 A, Vector2 B) Curve, float At, float Y)[] stops)
    {
        var jump = visual.Compositor.CreateScalarKeyFrameAnimation();
        foreach (var (curve, at, y) in stops) jump.InsertKeyFrame(at, y, visual.Compositor.CreateCubicBezierEasingFunction(curve.A, curve.B));
        (jump.Duration, jump.DelayTime, jump.DelayBehavior) = (Time(ms), Time(wait), AnimationDelayBehavior.SetInitialValueBeforeDelay);
        visual.StartAnimation("Translation.Y", jump);
    }

    /// Lets the next change of place be a glide there, from wherever it is on its way now.
    public static void Glide(Visual visual, double ms, double wait, (Vector2 A, Vector2 B) curve)
    {
        var glide = visual.Compositor.CreateVector3KeyFrameAnimation();
        glide.InsertExpressionKeyFrame(0, "this.StartingValue");
        glide.InsertExpressionKeyFrame(1, "this.FinalValue", visual.Compositor.CreateCubicBezierEasingFunction(curve.A, curve.B));
        (glide.Target, glide.Duration, glide.DelayTime, glide.DelayBehavior) = ("Offset", Time(ms), Time(wait), AnimationDelayBehavior.SetInitialValueBeforeDelay);
        var all = visual.Compositor.CreateImplicitAnimationCollection();
        all["Offset"] = glide;
        visual.ImplicitAnimations = all;
    }

    public static void Widen(FrameworkElement part, double width, double ms, (Vector2 A, Vector2 B) curve)
    {
        var grow = new DoubleAnimationUsingKeyFrames { EnableDependentAnimation = true, KeyFrames = { new SplineDoubleKeyFrame { Value = width, KeyTime = Time(ms), KeySpline = new() { ControlPoint1 = curve.A.ToPoint(), ControlPoint2 = curve.B.ToPoint() } } } };
        Storyboard.SetTarget(grow, part);
        Storyboard.SetTargetProperty(grow, "Width");
        new Storyboard { Children = { grow } }.Begin();
    }
}

/// What the icons lie on: acrylic with an edge and a shadow. All of it follows one number, half its width, and Windows' compositor animates that together with the icons, however busy this app is.
partial class Plate : Grid
{
    const float Room = 16; // for the shadow

    readonly CompositionPropertySet shape;
    readonly CompositionColorBrush edge;
    double half;

    public Plate(SystemBackdrop material, float height, float round)
    {
        var make = ElementCompositionPreview.GetElementVisual(this).Compositor;
        shape = make.CreatePropertySet();
        shape.InsertScalar("Half", 0);
        shape.InsertScalar("Middle", 0);
        SizeChanged += (_, e) => shape.InsertScalar("Middle", (float)e.NewSize.Width / 2);
        void Follow(CompositionObject what, string property, string formula)
        {
            var follow = make.CreateExpressionAnimation(formula);
            follow.SetReferenceParameter("shape", shape);
            what.StartAnimation(property, follow);
        }
        ShapeVisual Outline(float inset, CompositionBrush paint)
        {
            var line = make.CreateRoundedRectangleGeometry();
            line.CornerRadius = new(round - inset);
            Follow(line, "Offset", $"Vector2(shape.Middle - shape.Half + {inset + Room}, {inset + Room})");
            Follow(line, "Size", $"Vector2(Max(0, 2 * (shape.Half - {inset})), {height - 2 * inset})");
            var drawn = make.CreateSpriteShape(line);
            (drawn.StrokeBrush, drawn.StrokeThickness) = (paint, 1);
            var visual = make.CreateShapeVisual();
            (visual.RelativeSizeAdjustment, visual.Size, visual.Offset) = (Vector2.One, new(2 * Room), new(-Room, -Room, 0)); // it cuts off what is outside of it
            visual.Shapes.Add(drawn);
            return visual;
        }

        var all = make.CreateContainerVisual();
        all.RelativeSizeAdjustment = Vector2.One;
        for (int ring = 0; ring < 10; ring++) // the shadow: each line around the dock is a little fainter
            all.Children.InsertAtBottom(Outline(-ring - 0.5f, make.CreateColorBrush(Windows.UI.Color.FromArgb((byte)(0.22 * (10 - ring) * (10 - ring)), 0, 0, 0))));
        Border under = new(), over = new();
        ElementCompositionPreview.SetElementChildVisual(under, all);
        Children.Add(under);

        // The acrylic comes in a left and a right half, because only a whole piece of it can have round corners. They move apart and together, and each is cut off in the middle.
        for (int side = 0; side < 2; side++)
        {
            var glass = new SystemBackdropElement { SystemBackdrop = material, CornerRadius = new CornerRadius(round) };
            var half = new Grid { Children = { glass } };
            var cut = make.CreateRectangleClip(0, 0, 0, height);
            Follow(cut, side == 0 ? "Right" : "Left", "shape.Middle");
            if (side == 1) Follow(cut, "Right", "2 * shape.Middle");
            var visual = ElementCompositionPreview.GetElementVisual(half);
            (visual.Clip, visual.BorderMode) = (cut, CompositionBorderMode.Soft);
            ElementCompositionPreview.SetIsTranslationEnabled(glass, true);
            Follow(ElementCompositionPreview.GetElementVisual(glass), "Translation.X", side == 0 ? "shape.Middle - shape.Half" : "shape.Half - shape.Middle");
            Children.Add(half);
        }
        ElementCompositionPreview.SetElementChildVisual(over, Outline(0.5f, edge = make.CreateColorBrush()));
        Children.Add(over);
        Height = height;
    }

    public bool Light { set => edge.Color = Windows.UI.Color.FromArgb((byte)(value ? 0x66 : 0x1A), 255, 255, 255); }

    public void Resize(double half, double wait)
    {
        if (half == this.half) return;
        if (this.half == 0) shape.InsertScalar("Half", (float)half);
        else
        {
            var grow = shape.Compositor.CreateScalarKeyFrameAnimation();
            grow.InsertKeyFrame(1, (float)half, shape.Compositor.CreateCubicBezierEasingFunction(Motion.Travel.A, Motion.Travel.B));
            (grow.Duration, grow.DelayTime) = (Motion.Time(Motion.TravelTime), Motion.Time(wait));
            shape.StartAnimation("Half", grow);
        }
        this.half = half;
    }
}

/// The floating taskbar at the bottom. It is as wide as its icons.
partial class Dock : Bar
{
    public const double Gap = 12, Size = 64;
    const double Edge = 2; // with the space around a plate that makes 6, as above and below it

    readonly Canvas icons = new() { Height = Size + Gap, VerticalAlignment = VerticalAlignment.Bottom }; // down to the edge of the screen, where the mouse ends up by itself
    readonly Grid root;
    readonly TaskbarAcrylic acrylic = new();
    readonly Plate plate;
    readonly DockButton start = new("Start"), taskView = new("Task view");
    readonly Dictionary<string, DockButton> apps = [];
    List<DockButton> slots; // everything in the dock from left to right, also an app that is on its way out
    readonly Preview preview;
    static readonly uint FromShell = PInvoke.RegisterWindowMessage("SHELLHOOK");
    readonly HashSet<HWND> calling = []; // windows that want attention, until they are in front
    List<Taskbar.AppButton> pinned = [];
    bool light = true;
    double sharp; // the scale the pictures were made for

    static readonly string OrderFile = Path.Combine(Program.Folder, "order.txt");
    List<string>? order = File.Exists(OrderFile) ? [.. File.ReadAllLines(OrderFile)] : null; // the user's own, from the first icon they drag. Until then it is the taskbar's.
    DockButton? held; // the mouse button is down on it
    double grip; // where on the icon the mouse took it
    bool dragging;
    DockButton? over; // a dragged file is on it

    public Dock(Preview preview) : base("Dock", PInvoke.ABE_BOTTOM, Size + Gap + 8)
    {
        this.preview = preview;
        slots = [start, taskView];
        foreach (var button in slots) { icons.Children.Add(button); Watch(button); }
        start.Click += (_, _) => { preview.Close(); Panels.FromBottom(CentreOf(start), () => App.Press(VIRTUAL_KEY.VK_LWIN)); };
        start.RightTapped += (_, e) => { e.Handled = true; preview.Close(); Panels.FromBottom(CentreOf(start), () => App.Press(VIRTUAL_KEY.VK_LWIN, VIRTUAL_KEY.VK_X)); };
        taskView.Click += (_, _) => { preview.Close(); App.Press(VIRTUAL_KEY.VK_LWIN, VIRTUAL_KEY.VK_TAB); };

        plate = new Plate(acrylic, (float)Size, 12) { Margin = new Thickness(0, 0, 0, Gap), VerticalAlignment = VerticalAlignment.Bottom };
        root = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { plate, icons }, Visibility = Visibility.Collapsed }; // until the first list of apps is here
        root.RightTapped += (_, e) => Menu(root, e.GetPosition(root));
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
        if (slots == null) return; // still being made
        if (sharp != Scale) Pictures(); // the screen's scale changed
        Arrange();
    }

    public void SetLight(bool value)
    {
        light = value;
        root.RequestedTheme = value ? ElementTheme.Light : ElementTheme.Dark;
        acrylic.Light = plate.Light = value;
        Pictures();
    }

    void Pictures()
    {
        sharp = Scale;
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
        if (pinned.Count == 0 || dragging) return; // not read yet, or not now
        var open = new Dictionary<string, (string Id, List<HWND> Windows)>();
        foreach (var window in Apps.Windows())
        {
            if (Apps.Id(window) is not { } id) continue;
            string key = Apps.Key(id);
            if (!open.TryGetValue(key, out var app)) open[key] = app = (id, []);
            app.Windows.Add(window);
        }

        // The taskbar's order; an app it doesn't show yet goes at the end until it does. If the user has an order of their own, that comes first.
        var all = pinned.Select(button => (Key: Apps.Key(button.Id), button.Id)).Concat(open.Select(app => (app.Key, app.Value.Id))).DistinctBy(app => app.Key).ToList();
        if (order != null) all = [.. all.OrderBy(app => order.IndexOf(app.Key) is var at and >= 0 ? at : int.MaxValue)];
        foreach (string key in apps.Keys.Except(all.Select(app => app.Key)).ToList()) Remove(key);

        bool first = apps.Count == 0;
        var now = new List<DockButton> { start, taskView };
        DockButton? added = null;
        foreach (var (key, id) in all)
        {
            if (!apps.TryGetValue(key, out var button))
            {
                apps[key] = button = added = NewButton(key, id);
                Draw(button);
            }
            now.Add(button);
        }
        for (int i = 0; i < slots.Count; i++) if (slots[i].Gone) now.Insert(Math.Min(i, now.Count), slots[i]); // it keeps its place until it is out of sight
        if (!now.SequenceEqual(slots))
        {
            var fresh = now.Except(slots).ToList();
            slots = now;
            double wait = Arrange(first || added == null ? -1 : now.IndexOf(added), opening: true);
            foreach (var button in fresh)
            {
                if (!first) button.Arrive(wait);
                icons.Children.Add(button);
            }
            Settle();
        }

        var front = Apps.Front();
        calling.Remove(front);
        foreach (var (key, button) in apps) button.SetWindows(open.TryGetValue(key, out var app) ? app.Windows : [], front, calling);
        if (first) Appear();
        Keys.Number = order == null ? null : Go;
        if (preview.For is { Owner: DockButton owner } shown) preview.Open(shown with { Windows = owner.Windows, Centre = CentreOf(owner) });
    }

    /// Its icon drops out of the dock, and then the others close the gap.
    async void Remove(string key)
    {
        var button = apps[key];
        apps.Remove(key);
        if (button.WasOpen && order?.Remove(key) == true) Save(); // next time it opens it goes at the end again, as on the taskbar
        if (preview.For?.Owner == button) preview.Close();
        button.Leave();
        await Task.Delay(Motion.Time(DockButton.LeaveTime));
        int at = slots.IndexOf(button);
        slots.RemoveAt(at);
        icons.Children.Remove(button);
        if (!dragging) Arrange(at, opening: false);
    }

    /// Every icon goes to its place and the dock gets as wide as they need, one after the other like on the taskbar: where an icon comes, the farthest one makes room first; where one went, the nearest one moves up first.
    /// Returns how long to wait until there is room.
    double Arrange(int at = -1, bool opening = false, bool dragged = false)
    {
        double wide = ScreenWidth / Scale, cell = Math.Min(DockButton.CellWidth, (wide - 2 * Gap - 2 * Edge) / slots.Count);
        double left = Math.Round((wide - cell * slots.Count - 2 * Edge) / 2 * Scale) / Scale, last = 0;
        int far = at < 0 ? 0 : Math.Max(at, slots.Count - 1 - at);
        double step = Math.Min(17, 100.0 / Math.Max(1, far));
        for (int i = 0; i < slots.Count; i++)
        {
            double wait = at < 0 ? 0 : step * (opening ? far - Math.Abs(i - at) : i < at ? at - i - 1 : i - at);
            if (i != at || !opening) last = Math.Max(last, wait);
            slots[i].Width = cell;
            if (slots[i] != held || !dragging) slots[i].MoveTo(left + Edge + i * cell, wait, dragged);
        }
        plate.Resize(wide / 2 - left, opening ? 0 : last);
        Reach(wide / 2 - left, opening ? 0 : last + Motion.TravelTime);
        Settle();
        return last + 175;
    }

    double reach;

    /// Clicks beside the dock are for the desktop. A smaller dock first has to finish getting smaller.
    async void Reach(double half, double wait)
    {
        double before = reach;
        reach = half;
        if (half < before) await Task.Delay(Motion.Time(wait));
        if (reach != half) return; // changed again meanwhile
        int middle = ScreenWidth / 2, pixels = (int)((half + 16) * Scale); // with its shadow
        PInvoke.SetWindowRgn(Handle, PInvoke.CreateRectRgn(middle - pixels, 0, middle + pixels, (int)Math.Ceiling((Size + Gap + 8) * Scale)), true);
    }

    void Settle()
    {
        root.UpdateLayout();
        Panels.StartX = CentreOf(start);
    }

    /// The whole dock comes up from the edge of the screen.
    void Appear()
    {
        root.Visibility = Visibility.Visible;
        ElementCompositionPreview.SetIsTranslationEnabled(root, true);
        Motion.Jump(ElementCompositionPreview.GetElementVisual(root), 500, 0, (Motion.Stop, 0, (float)(Size + Gap + 8)), (Motion.Stop, 1, 0));
    }

    /// The Windows key and a number: the app at that place. Windows would go by its own order.
    void Go(int number)
    {
        if (slots.Skip(2).Where(button => !button.Gone).ElementAtOrDefault(number) is not { } button) return;
        if (button.Windows.Count > 1) Apps.Activate(button.IsFront ? button.Windows[^1] : button.Windows[0]); // from one to the next
        else Click(button);
    }

    /// An app can be dragged to another place. The others make room while it moves.
    void LetDrag(DockButton button)
    {
        void On(RoutedEvent what, Action<PointerRoutedEventArgs> act) => button.AddHandler(what, new PointerEventHandler((_, e) => act(e)), true); // a button keeps these for itself otherwise
        double X(PointerRoutedEventArgs e) => e.GetCurrentPoint(icons).Position.X;
        On(UIElement.PointerPressedEvent, e =>
        {
            if (held == null && e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) (held, grip) = (button, X(e) - Canvas.GetLeft(button));
        });
        On(UIElement.PointerMovedEvent, e =>
        {
            if (held != button) return;
            double x = X(e) - grip, first = Canvas.GetLeft(taskView) + button.Width;
            if (!dragging)
            {
                if (Math.Abs(x - Canvas.GetLeft(button)) < 4) return;
                dragging = true;
                preview.Close();
                button.Lift(true);
            }
            x = Math.Clamp(x, first, first + (slots.Count - 3) * button.Width);
            button.Follow(x);
            double place = 2 + (x - first) / button.Width;
            int at = slots.IndexOf(button);
            if (Math.Abs(place - at) < 0.6) return; // a little more than half, or it would tremble in the middle
            slots.RemoveAt(at);
            slots.Insert((int)Math.Round(place), button);
            Arrange(dragged: true);
        });
        foreach (var let in new[] { UIElement.PointerReleasedEvent, UIElement.PointerCanceledEvent, UIElement.PointerCaptureLostEvent }) On(let, _ => Drop(button));
    }

    void Drop(DockButton button)
    {
        if (held != button) return;
        held = null;
        if (!dragging) return;
        button.Lift(false);
        order = Ordered(order, [.. slots.Where(slot => slot.Key != "").Select(slot => slot.Key)]);
        Save();
        DispatcherQueue.TryEnqueue(() => // after the click that ends the drag
        {
            dragging = false;
            Arrange(dragged: true);
            Refresh();
        });
    }

    void Save() => File.WriteAllLines(OrderFile, order!);

    /// What is in the dock now, and what is not there at the moment behind the app it was behind before.
    public static List<string> Ordered(List<string>? before, List<string> now)
    {
        for (int i = 0; i < before?.Count; i++)
            if (!now.Contains(before[i])) now.Insert(i == 0 ? 0 : now.IndexOf(before[i - 1]) + 1, before[i]);
        return now;
    }

    DockButton NewButton(string key, string id)
    {
        var button = new DockButton(Apps.Name(id)) { Key = key, Id = id };
        button.Click += (_, _) => { if (!dragging) Click(button); };
        Watch(button);
        LetDrag(button);
        button.AllowDrop = true;
        button.DragEnter += async (_, _) => // a file that is held over an app for a moment: its window comes to the front, to drop it there
        {
            over = button;
            await Task.Delay(500);
            if (over == button && button.Windows.Count > 0) Apps.Activate(button.Windows[0]);
        };
        button.DragLeave += (_, _) => over = null;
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
        button.PointerEntered += (_, _) => { if (!dragging) preview.Hover(new(button, AutomationProperties.GetName(button), button.Windows, button.Id, CentreOf(button), Below: false)); };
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
}

/// One icon in the dock, with the mark under it that says whether the app is open.
partial class DockButton : Button
{
    public const double CellWidth = 60, PictureSize = 32, LeaveTime = 167;
    const float Below = 52; // out of sight

    public string Key = "", Id = "";
    public List<HWND> Windows { get; private set; } = [];
    public bool IsFront { get; private set; }
    public bool WasOpen { get; private set; }
    public bool Gone { get; private set; }

    readonly ContentPresenter picture = new() { Width = PictureSize, Height = PictureSize, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
    readonly Border mark = new() { Width = 0, Height = 3, CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 7) };
    readonly Border plate = new() { Margin = new Thickness((CellWidth - 52) / 2, 6, (CellWidth - 52) / 2, 6), CornerRadius = new CornerRadius(6), Opacity = 0, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(167) } };
    readonly Visual visual, whole;
    bool calls, arriving, lifted;
    long since; // when it was put into the dock
    double shown;

    public DockButton(string name)
    {
        Style = (Style)App.Current.Resources["TaskbarButton"];
        Width = CellWidth;
        Height = Dock.Size + Dock.Gap; // the space below the dock belongs to the icon above it
        Padding = new Thickness((CellWidth - 52) / 2, 6, (CellWidth - 52) / 2, 6 + Dock.Gap);
        Content = new Grid
        {
            Height = Dock.Size, VerticalAlignment = VerticalAlignment.Top, Children = { plate, picture, mark },
            Clip = new RectangleGeometry { Rect = new(-CellWidth, -CellWidth, 3 * CellWidth, CellWidth + Dock.Size) }, // icons come and go through the lower edge of the dock
        };
        AutomationProperties.SetName(this, name);
        mark.Style = (Style)App.Current.Resources["OpenMark"];

        whole = ElementCompositionPreview.GetElementVisual(this);
        visual = ElementCompositionPreview.GetElementVisual(picture);
        visual.CenterPoint = new Vector3((float)PictureSize / 2, (float)PictureSize / 2, 0);
        ElementCompositionPreview.SetIsTranslationEnabled(picture, true);
        AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => ScaleTo(0.79f)), true);
        foreach (var let in new[] { PointerReleasedEvent, PointerCanceledEvent, PointerCaptureLostEvent, PointerExitedEvent })
            AddHandler(let, new PointerEventHandler((_, _) => { if (!lifted) ScaleTo(1); }), true);
        Loaded += (_, _) => since = Environment.TickCount64;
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

    /// To its place in the dock: a glide, or quicker while the user drags icons around.
    public void MoveTo(double x, double wait, bool quick)
    {
        if (Canvas.GetLeft(this) == x) return;
        bool placed = since != 0 && Environment.TickCount64 - since > 50; // until then it has no place to come from
        if (placed && quick) Motion.Glide(whole, 333, 0, Motion.Stop); else if (placed) Motion.Glide(whole, Motion.TravelTime, wait, Motion.Travel);
        Canvas.SetLeft(this, x);
    }

    /// With the mouse, without any delay.
    public void Follow(double x)
    {
        whole.ImplicitAnimations = null;
        Canvas.SetLeft(this, x);
    }

    /// Taken out of the row by the mouse: only the icon, a little bigger.
    public void Lift(bool up)
    {
        lifted = up;
        Canvas.SetZIndex(this, up ? 1 : 0);
        ScaleTo(up ? 1.17f : 1);
        if (up) VisualStateManager.GoToState(this, "Normal", true);
        ShowState();
    }

    /// A little jump: up (-1) when the app opens, down (1) when it is minimised.
    public void Bounce(int direction) =>
        Motion.Jump(visual, 583, 0, (Motion.Stop, 0.17f, 4 * direction), (Motion.Stop, 0.38f, 4 * direction), (Motion.Both, 0.62f, -1.4f * direction), (Motion.Both, 1, 0));

    /// Comes up through the lower edge of the dock once there is room for it. Its mark follows.
    public async void Arrive(double wait)
    {
        arriving = true;
        Motion.Jump(visual, 433, wait, (Motion.Stop, 0, Below), (Motion.Rise, 0.44f, -4.5f), (Motion.Stop, 0.55f, -4.5f), (Motion.Both, 0.8f, 0.7f), (Motion.Both, 1, 0));
        await Task.Delay(Motion.Time(wait + 190));
        arriving = false;
        ShowState();
    }

    public void Leave()
    {
        Gone = true;
        IsHitTestVisible = false;
        ShowState();
        Motion.Jump(visual, LeaveTime, 0, (Motion.Fall, 1, Below));
    }

    public void Draw(DataTemplate drawing) => picture.Content = drawing.LoadContent();
    public void Draw(ImageSource source) => picture.Content = new Image { Source = source, Width = PictureSize, Height = PictureSize };

    public void SetWindows(List<HWND> windows, HWND front, HashSet<HWND> calling)
    {
        (Windows, IsFront, calls) = (windows, windows.Contains(front), windows.Exists(calling.Contains));
        WasOpen |= windows.Count > 0;
        ShowState();
    }

    void ShowState()
    {
        bool plain = Gone || arriving || lifted;
        double width = plain || Windows.Count == 0 ? 0 : calls ? 32 : IsFront ? 16 : 6;
        if (width > 0) mark.Style = (Style)App.Current.Resources[calls ? "CallingMark" : IsFront ? "FrontMark" : "OpenMark"];
        if (calls || IsFront) plate.Style = (Style)App.Current.Resources[calls ? "CallingPlate" : "FrontPlate"];
        plate.Opacity = !plain && (calls || IsFront) ? 1 : 0;
        if (shown == width) return;
        shown = width;
        Motion.Widen(mark, width, width == 0 ? 150 : 333, width == 0 ? Motion.Fall : Motion.Stop);
    }
}

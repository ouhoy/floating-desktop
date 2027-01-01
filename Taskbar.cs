using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace FloatingDesktop;

/// The normal Windows taskbar. It keeps running, but invisibly, and stays the source of everything the dock and the top bar show:
/// pinned apps, status icons, weather, right-click menus.
static class Taskbar
{
    // ponytail: main screen only; other screens keep their own taskbar until the dock supports them.
    public static HWND Window
    {
        get
        {
            var window = PInvoke.FindWindow("Shell_TrayWnd", null);
            return window == Tray.Window ? PInvoke.FindWindowEx(default, window, "Shell_TrayWnd", null) : window;
        }
    }

    public record AppButton(string Id, string Name);
    /// One of the icons near the clock. Most are drawn with one or two characters of an icon font, on top of each other.
    public record StatusIcon(string Kind, string Name, string[] Text, uint? Colour);
    public record Contents(List<AppButton> Apps, List<StatusIcon> Icons) { public string Weather = ""; }

    const int SeeThrough = (int)(WINDOW_EX_STYLE.WS_EX_LAYERED | WINDOW_EX_STYLE.WS_EX_TRANSPARENT);

    public static bool Visible => (PInvoke.GetWindowLong(Window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE) & SeeThrough) != SeeThrough;

    /// Fully transparent, and clicks go through it. Windows forgets this by itself when Explorer restarts.
    public static void Hide()
    {
        var window = Window;
        PInvoke.SetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, PInvoke.GetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE) | SeeThrough);
        PInvoke.SetLayeredWindowAttributes(window, default, 0, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
    }

    /// Until Hide: still invisible, but in front of everything, and a click goes to it.
    public static void TakeClicks()
    {
        var window = Window;
        PInvoke.SetLayeredWindowAttributes(window, default, 1, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA); // clicks go through one with nothing at all to see
        PInvoke.SetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, PInvoke.GetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE) & ~(int)WINDOW_EX_STYLE.WS_EX_TRANSPARENT);
        PInvoke.SetWindowPos(window, HWND.HWND_TOPMOST, 0, 0, 0, 0, SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOSENDCHANGING);
    }

    public static void Show()
    {
        var window = Window;
        PInvoke.SetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, PInvoke.GetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE) & ~SeeThrough);
    }

    public const int Top = 1, Bottom = 3;

    /// The edge of the screen it is on, which is Windows' own setting "Taskbar position".
    public static int Edge
    {
        get => Registry.GetValue(Settings, "TaskbarLocation", Bottom) as int? ?? Bottom;
        set => Registry.SetValue(Settings, "TaskbarLocation", value);
    }
    const string Settings = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    public static bool AtTop => PInvoke.GetWindowRect(Window, out RECT place) && place.top <= 0 && place.Height < PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSCREEN) / 2;

    /// With this it takes no room on the screen, for when the dock takes none either. Windows only tells until the top bar takes the taskbar's place for other programs.
    public static unsafe bool HidesItself
    {
        get
        {
            var data = new APPBARDATA { cbSize = (uint)sizeof(APPBARDATA) };
            return hidesItself ??= ((uint)PInvoke.SHAppBarMessage(PInvoke.ABM_GETSTATE, ref data) & PInvoke.ABS_AUTOHIDE) != 0;
        }
        set
        {
            hidesItself = value;
            var data = new APPBARDATA { cbSize = (uint)sizeof(APPBARDATA), lParam = value ? (int)PInvoke.ABS_AUTOHIDE : 0 };
            PInvoke.SHAppBarMessage(PInvoke.ABM_SETSTATE, ref data);
        }
    }

    static bool? hidesItself;

    /// It hides itself, and is out of the screen now.
    public static bool IsAway => PInvoke.GetWindowRect(Window, out RECT place) && place.top > PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSCREEN) - place.Height;

    static readonly string Kept = Path.Combine(Program.Folder, "taskbar.txt");

    /// Remembers how the user has the taskbar. In a file, because the app may end in any way before it can give that back.
    public static void Keep()
    {
        Directory.CreateDirectory(Program.Folder);
        bool hides = HidesItself; // as long as Windows still tells
        if (!File.Exists(Kept)) File.WriteAllText(Kept, $"{Edge} {hides}");
        Edge = Bottom;
    }

    public static void GiveBack()
    {
        Fade.GiveBack();
        if (File.Exists(Kept) && File.ReadAllText(Kept).Split(' ') is [var edge, var hides])
        {
            HidesItself = hides == "True";
            Edge = int.Parse(edge);
            File.Delete(Kept);
        }
        Show();
    }

    static RECT? shifted;

    /// Puts its Start button where the dock has one, until ShiftBack. Windows opens the menu of Start relative to that, and when the menu itself is moved, Windows pulls it back on every frame.
    public static void Shift(int x)
    {
        try
        {
            if (Find(UIA_PROPERTY_ID.UIA_AutomationIdPropertyId, "StartButton") is not { } start || !PInvoke.GetWindowRect(Window, out RECT now)) return;
            var button = start.CurrentBoundingRectangle;
            Move(now.left + x - (button.left + button.right) / 2, Panels.DockTop);
            if (PInvoke.GetWindowRect(Window, out now)) shifted = now;
        }
        catch (Exception problem) when (IsBusy(problem)) { } // the menu opens a little beside it
    }

    /// Whether a click there goes to it.
    public static bool IsAt(int x, int y) => PInvoke.GetAncestor(PInvoke.WindowFromPoint(new(x, y)), GET_ANCESTOR_FLAGS.GA_ROOT) == Window;

    /// Now and then it goes back by itself.
    public static void StayShifted()
    {
        if (shifted is { } there && PInvoke.GetWindowRect(Window, out RECT now) && !now.Equals(there)) Move(there.left, there.top);
    }

    public static void ShiftBack()
    {
        if (PInvoke.GetWindowRect(Window, out RECT now) && now.Equals(shifted)) Move(0, PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSCREEN) - now.Height); // or Windows has moved it since
        shifted = null;
    }

    static void Move(int x, int y) => PInvoke.SetWindowPos(Window, default, x, y, 0, 0, Panels.Move | SET_WINDOW_POS_FLAGS.SWP_NOSENDCHANGING); // it would say no

    static int? misses = 0; // until it has worked once. An older Windows doesn't have that setting, but a busy one is only late.

    /// Takes a few hundredths of a second.
    public static async Task MoveTo(int edge)
    {
        if (misses == 3) return;
        Edge = edge;
        for (int i = 0; i < 100; i++)
        {
            if (AtTop == (edge == Top))
            {
                if (AtTop) misses = null;
                Tray.GoInFront();
                return;
            }
            await Task.Delay(5);
        }
        misses++;
        Edge = Bottom;
    }

    static readonly Lazy<IUIAutomation> automation = new(() => (IUIAutomation)new CUIAutomation8());

    /// Explorer is starting, or doesn't answer. .NET turns some of the answers into exceptions of its own.
    static bool IsBusy(Exception problem) => problem is System.Runtime.InteropServices.COMException or InvalidCastException or NullReferenceException or TimeoutException or InvalidOperationException or NotSupportedException or ArgumentException or UnauthorizedAccessException;

    /// Something in the taskbar is different now. Comes on any thread.
    public static event Action Changed = () => { };
    /// Whether it says so by itself. If not, it has to be read again and again.
    public static bool Speaks { get; private set; }
    static HWND heard;

    sealed class Ear : IUIAutomationPropertyChangedEventHandler, IUIAutomationStructureChangedEventHandler
    {
        public void HandlePropertyChangedEvent(IUIAutomationElement sender, UIA_PROPERTY_ID what, object value) => Changed();
        public unsafe void HandleStructureChangedEvent(IUIAutomationElement sender, StructureChangeType what, Windows.Win32.System.Com.SAFEARRAY* id) => Changed();
    }

    static unsafe bool Listen(HWND window)
    {
        if (window == heard) return true; // it is another one after Explorer has started again
        try
        {
            var (taskbar, ear, name) = (automation.Value.ElementFromHandle(window), new Ear(), UIA_PROPERTY_ID.UIA_NamePropertyId);
            automation.Value.AddPropertyChangedEventHandlerNativeArray(taskbar, TreeScope.TreeScope_Subtree, null, ear, &name, 1);
            automation.Value.AddStructureChangedEventHandler(taskbar, TreeScope.TreeScope_Subtree, null, ear);
            heard = window;
            return true;
        }
        catch (Exception problem) when (IsBusy(problem)) { return false; }
    }

    /// Reads the taskbar the way a screen reader does. Slow (it asks another program), so call it off the main thread.
    public static Contents? Read()
    {
        var contents = Contained(out bool listening);
        Speaks = listening && contents != null;
        return contents;
    }

    static Contents? Contained(out bool listening)
    {
        var window = Window;
        listening = Listen(window); // first, or a change in between would be missed
        try
        {
            var ask = automation.Value.CreateCacheRequest();
            ask.AddProperty(UIA_PROPERTY_ID.UIA_NamePropertyId);
            ask.AddProperty(UIA_PROPERTY_ID.UIA_ClassNamePropertyId);
            ask.AddProperty(UIA_PROPERTY_ID.UIA_AutomationIdPropertyId);
            ask.TreeScope = TreeScope.TreeScope_Subtree;
            ask.TreeFilter = automation.Value.RawViewCondition;
            var contents = new Contents([], []);
            Walk(automation.Value.ElementFromHandleBuildCache(window, ask), contents);
            return contents.Apps.Count + contents.Icons.Count == 0 ? null : contents;
        }
        catch (Exception problem) when (IsBusy(problem)) { return null; }
    }

    static void Walk(IUIAutomationElement element, Contents contents)
    {
        string id = element.CachedAutomationId.ToString(), kind = element.CachedClassName.ToString(), name = element.CachedName.ToString();
        if (id.StartsWith("Appid: ")) contents.Apps.Add(new(id["Appid: ".Length..], name));
        if (id == Widgets) { contents.Weather = name; return; }
        if (id == "SystemTrayIcon")
        {
            var texts = new List<IUIAutomationElement>();
            Texts(element, texts);
            var words = texts.Select(text => text.CachedName.ToString()).ToArray();
            uint? colour = null;
            if (words.Length == 2 && Fonts.IsBattery(words[1])) colour = Colour(texts[1]);
            contents.Icons.Add(new(kind.Split('.')[^1], name, words, colour));
            return;
        }
        for (int i = 0, count = Children(element, out var children); i < count; i++) Walk(children!.GetElement(i), contents);
    }

    static int Children(IUIAutomationElement element, out IUIAutomationElementArray? children)
    {
        children = element.GetCachedChildren();
        return children?.Length ?? 0;
    }

    static void Texts(IUIAutomationElement element, List<IUIAutomationElement> found)
    {
        if (element.CachedClassName.ToString() == "TextBlock" && element.CachedName.ToString().Trim() != "") found.Add(element);
        for (int i = 0, count = Children(element, out var children); i < count; i++) Texts(children!.GetElement(i), found);
    }

    static uint? Colour(IUIAutomationElement text)
    {
        var range = ((IUIAutomationTextPattern)text.GetCurrentPattern(UIA_PATTERN_ID.UIA_TextPatternId)).DocumentRange;
        return range.GetAttributeValue(UIA_TEXTATTRIBUTE_ID.UIA_ForegroundColorAttributeId) is int bgr ? (uint)((bgr & 0xFF) << 16 | bgr & 0xFF00 | bgr >> 16 & 0xFF) : null;
    }

    static IUIAutomationElement? Find(UIA_PROPERTY_ID property, string value) =>
        automation.Value.ElementFromHandle(Window).FindFirst(TreeScope.TreeScope_Descendants, automation.Value.CreatePropertyCondition(property, value));

    /// Does what a click on a status icon would do.
    public static Task Press(string name) => Ask(name, element =>
    {
        if (element.GetCurrentPattern(UIA_PATTERN_ID.UIA_InvokePatternId) is IUIAutomationInvokePattern button) button.Invoke();
        else if (element.GetCurrentPattern(UIA_PATTERN_ID.UIA_TogglePatternId) is IUIAutomationTogglePattern widgets) widgets.Toggle();
    });

    /// Opens the button's own right-click menu. Panels then moves it next to the icon that was clicked.
    public static Task Menu(string name) => Ask(name, element => ((IUIAutomationElement3)element).ShowContextMenu());

    public const string Widgets = "WidgetsButton";

    /// name: an app's id as "Appid: …", the widgets button, or what a status icon is called.
    static Task Ask(string name, Action<IUIAutomationElement> action) => Task.Run(async () =>
    {
        try
        {
            for (int i = 0; i < 40; i++) // one that hides itself has no buttons until a moment after it has come out
            {
                if (Find(name == Widgets || name.StartsWith("Appid: ") ? UIA_PROPERTY_ID.UIA_AutomationIdPropertyId : UIA_PROPERTY_ID.UIA_NamePropertyId, name) is { } element)
                {
                    action(element);
                    return;
                }
                await Task.Delay(20);
            }
        }
        catch (Exception problem) when (IsBusy(problem)) { } // or the button just went away
    });
}

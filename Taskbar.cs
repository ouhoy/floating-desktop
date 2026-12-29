using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;

namespace FloatingDesktop;

/// The normal Windows taskbar. It keeps running, but invisibly, and stays the source of everything the dock and the top bar show:
/// pinned apps, status icons, weather, right-click menus.
static class Taskbar
{
    // ponytail: main screen only; other screens keep their own taskbar until the dock supports them.
    public static HWND Window => PInvoke.FindWindow("Shell_TrayWnd", null);

    public record AppButton(string Id, string Name);
    /// One of the icons near the clock. Most are drawn with one or two characters of an icon font, on top of each other.
    public record StatusIcon(string Kind, string Name, string[] Text, uint? Colour);
    public record Contents(List<AppButton> Apps, List<StatusIcon> Icons, List<string> Weather);

    const int SeeThrough = (int)(WINDOW_EX_STYLE.WS_EX_LAYERED | WINDOW_EX_STYLE.WS_EX_TRANSPARENT);

    public static bool Visible => (PInvoke.GetWindowLong(Window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE) & SeeThrough) != SeeThrough;

    /// Fully transparent, and clicks go through it. Windows forgets this by itself when Explorer restarts.
    public static void Hide()
    {
        var window = Window;
        PInvoke.SetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, PInvoke.GetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE) | SeeThrough);
        PInvoke.SetLayeredWindowAttributes(window, default, 0, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
    }

    public static void Show()
    {
        var window = Window;
        PInvoke.SetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, PInvoke.GetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE) & ~SeeThrough);
    }

    static readonly Lazy<IUIAutomation> automation = new(() => (IUIAutomation)new CUIAutomation8());

    /// Reads the taskbar the way a screen reader does. Slow (it asks another program), so call it off the main thread.
    public static Contents? Read()
    {
        try
        {
            var ask = automation.Value.CreateCacheRequest();
            ask.AddProperty(UIA_PROPERTY_ID.UIA_NamePropertyId);
            ask.AddProperty(UIA_PROPERTY_ID.UIA_ClassNamePropertyId);
            ask.AddProperty(UIA_PROPERTY_ID.UIA_AutomationIdPropertyId);
            ask.TreeScope = TreeScope.TreeScope_Subtree;
            ask.TreeFilter = automation.Value.RawViewCondition;
            var contents = new Contents([], [], []);
            Walk(automation.Value.ElementFromHandleBuildCache(Window, ask), contents);
            return contents.Apps.Count + contents.Icons.Count == 0 ? null : contents;
        }
        catch (Exception problem) when (problem is System.Runtime.InteropServices.COMException or InvalidCastException or NullReferenceException) { return null; } // Explorer is starting or busy
    }

    static void Walk(IUIAutomationElement element, Contents contents)
    {
        string id = element.CachedAutomationId.ToString(), kind = element.CachedClassName.ToString(), name = element.CachedName.ToString();
        if (id.StartsWith("Appid: ")) contents.Apps.Add(new(id["Appid: ".Length..], name));
        if (id is "SystemTrayIcon" or "WidgetsButton")
        {
            var texts = new List<IUIAutomationElement>();
            Texts(element, texts);
            var words = texts.Select(text => text.CachedName.ToString()).ToArray();
            if (id == "WidgetsButton") { contents.Weather.AddRange(words); return; }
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

    /// How much of a panel's window, from the bottom up, is really used.
    public static int? PanelHeight(HWND window)
    {
        try
        {
            var root = automation.Value.ElementFromHandle(window);
            RECT all = root.CurrentBoundingRectangle;
            int top = all.bottom;
            foreach (string part in new[] { "ControlCenterRegion", "MediaTransportControls", "NotificationCenterGrid", "CalendarCenterGrid" })
                if (root.FindFirst(TreeScope.TreeScope_Descendants, automation.Value.CreatePropertyCondition(UIA_PROPERTY_ID.UIA_AutomationIdPropertyId, part)) is { } found
                    && found.CurrentBoundingRectangle is { Height: > 40 } place) top = Math.Min(top, place.top);
            return top < all.bottom ? all.bottom - top : null;
        }
        catch (System.Runtime.InteropServices.COMException) { return null; }
    }

    static IUIAutomationElement? Find(UIA_PROPERTY_ID property, string value) =>
        automation.Value.ElementFromHandle(Window).FindFirst(TreeScope.TreeScope_Descendants, automation.Value.CreatePropertyCondition(property, value));

    /// Does what a click on the taskbar button would do.
    public static Task Press(string name) => Ask(name, element => ((IUIAutomationInvokePattern)element.GetCurrentPattern(UIA_PATTERN_ID.UIA_InvokePatternId)).Invoke());

    /// Opens the button's own right-click menu. Panels then moves it next to the icon that was clicked.
    public static Task Menu(string name) => Ask(name, element => ((IUIAutomationElement3)element).ShowContextMenu());

    /// name: an app's id as "Appid: …", or what a status icon is called.
    static Task Ask(string name, Action<IUIAutomationElement> action) => Task.Run(() =>
    {
        try
        {
            if (Find(name.StartsWith("Appid: ") ? UIA_PROPERTY_ID.UIA_AutomationIdPropertyId : UIA_PROPERTY_ID.UIA_NamePropertyId, name) is { } element) action(element);
        }
        catch (System.Runtime.InteropServices.COMException) { } // the button just went away
    });
}

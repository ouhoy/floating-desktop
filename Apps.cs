using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Graphics.Imaging;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.Shell.PropertiesSystem;
using Windows.Win32.UI.WindowsAndMessaging;

namespace FloatingDesktop;

/// Open windows, the apps they belong to, and the apps' pictures.
static class Apps
{
    /// Windows that belong on a taskbar, front-most first.
    public static unsafe List<HWND> Windows()
    {
        var found = new List<HWND>();
        PInvoke.EnumWindows((window, _) =>
        {
            if (!PInvoke.IsWindowVisible(window)) return true;
            int cloaked = 0;
            uint process;
            PInvoke.DwmGetWindowAttribute(window, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, 4);
            PInvoke.GetWindowThreadProcessId(window, &process);
            if (cloaked == 0 && process != Environment.ProcessId && HasButton(window)) found.Add(window);
            return true;
        }, default);
        return found;
    }

    /// Whether a window gets a button on the taskbar: not if it is a tool, belongs to another window, or asked to be left out.
    public static unsafe bool HasButton(HWND window)
    {
        var style = (WINDOW_EX_STYLE)PInvoke.GetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        if (!style.HasFlag(WINDOW_EX_STYLE.WS_EX_APPWINDOW)
            && (style.HasFlag(WINDOW_EX_STYLE.WS_EX_TOOLWINDOW) || style.HasFlag(WINDOW_EX_STYLE.WS_EX_NOACTIVATE) || !PInvoke.GetWindow(window, GET_WINDOW_CMD.GW_OWNER).IsNull)) return false;
        fixed (char* left = "ITaskList_Deleted") // the note Windows makes when an app asks for that
            return PInvoke.GetProp(window, left).IsNull && Title(window) != "";
    }

    public static string Title(HWND window)
    {
        Span<char> text = stackalloc char[256];
        return new string(text[..PInvoke.GetWindowText(window, text)]);
    }

    /// The same app can be named by its id, its path, or a path that starts with a folder's id. This makes them comparable.
    public static string Key(string id)
    {
        if (id.StartsWith('{') && id.IndexOf('}') is var end and > 0 && Guid.TryParse(id[..(end + 1)], out var folder)
            && PInvoke.SHGetKnownFolderPath(folder, 0, null, out var path).Succeeded)
            using (path) id = Marshal.PtrToStringUni(path.DangerousGetHandle()) + id[(end + 1)..];
        return id.ToLowerInvariant();
    }

    /// What groups windows into one icon: the app's own id if it has one, else the path of its program.
    public static unsafe string? Id(HWND window)
    {
        var kind = typeof(IPropertyStore).GUID;
        if (PInvoke.SHGetPropertyStoreForWindow(window, &kind, out object store).Succeeded)
        {
            string? id = Text((IPropertyStore)store, new PROPERTYKEY { fmtid = AppUserModel, pid = 5 });
            Marshal.ReleaseComObject(store);
            if (Exists(id)) return id;
        }
        uint process;
        PInvoke.GetWindowThreadProcessId(window, &process);
        using var handle = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, process);
        if (handle.IsInvalid) return null;
        Span<char> text = stackalloc char[1024];
        uint length = 1024;
        if (PInvoke.GetApplicationUserModelId(handle, ref length, text) == 0 && new string(text[..(int)(length - 1)]) is var app && Exists(app)) return app;
        length = 1024;
        if (!PInvoke.QueryFullProcessImageName(handle, 0, text, ref length)) return null;
        string program = new(text[..(int)length]);
        return Key(program) == ExplorerPath ? "Microsoft.Windows.Explorer" : program; // File Explorer's windows don't say which app they belong to
    }

    static readonly Guid AppUserModel = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    static readonly Guid Tile = new("86D40B4D-9069-443C-819A-2A54090DCCEC");
    static readonly string ExplorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe").ToLowerInvariant();
    static readonly Dictionary<string, bool> known = [];

    static bool Exists(string? id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        if (!known.TryGetValue(id, out bool exists)) known[id] = exists = Item(id) != null;
        return exists;
    }

    static unsafe string? Text(IPropertyStore store, PROPERTYKEY key)
    {
        try
        {
            store.GetValue(key, out PROPVARIANT value);
            string? text = PInvoke.PropVariantToStringAlloc(value, out PWSTR found).Succeeded ? found.ToString() : null;
            PInvoke.CoTaskMemFree(found);
            PInvoke.PropVariantClear(ref value);
            return text;
        }
        catch (COMException) { return null; }
    }

    static unsafe IShellItem2? Item(string id)
    {
        var kind = typeof(IShellItem2).GUID;
        foreach (string path in Path.IsPathRooted(id) ? new[] { id } : [@"shell:AppsFolder\" + id, Key(id)])
            fixed (char* text = path)
                if (PInvoke.SHCreateItemFromParsingName(text, null, &kind, out object item).Succeeded) return (IShellItem2)item;
        return null;
    }

    static unsafe string? Property(IShellItem2 item, Guid format, uint id)
    {
        try
        {
            item.GetString(new PROPERTYKEY { fmtid = format, pid = id }, out PWSTR text);
            string value = text.ToString();
            PInvoke.CoTaskMemFree(text);
            return value;
        }
        catch (COMException) { return null; }
    }

    public static unsafe string Name(string id)
    {
        if (Path.IsPathRooted(id) && File.Exists(id) && FileVersionInfo.GetVersionInfo(id).FileDescription is { Length: > 0 } description) return description;
        if (Item(id) is not { } item) return id;
        item.GetDisplayName(SIGDN.SIGDN_NORMALDISPLAY, out PWSTR text);
        string name = text.ToString();
        PInvoke.CoTaskMemFree(text);
        return name;
    }

    /// The app's icon in exactly this many pixels, from the same artwork the taskbar uses.
    public static async Task<ImageSource?> Icon(string id, int pixels, bool light)
    {
        var bits = await Task.Run(async () => // it can take a while, and the dock should keep moving
        {
            if (Item(id) is not { } item) return null;
            try { if (Artwork(item, pixels, light) is { } file) return await Load(file, pixels); }
            catch (Exception problem) when (problem is COMException or IOException or UnauthorizedAccessException or ArgumentException) { } // no artwork of its own: ask Windows for the icon
            return Drawn(item, pixels);
        });
        return bits == null ? null : Picture(bits, pixels, pixels);
    }

    /// Store apps ship a drawing for each size, with and without a coloured plate behind it. This finds the one the taskbar would pick.
    static string? Artwork(IShellItem2 item, int pixels, bool light)
    {
        string? folder = Property(item, AppUserModel, 15), logo = Property(item, Tile, 2);
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(logo)) return null;
        var resources = new ResourceManager(Path.Combine(folder, "resources.pri"));
        var want = resources.CreateResourceContext();
        want.QualifierValues["TargetSize"] = pixels.ToString();
        want.QualifierValues["AlternateForm"] = light ? "LIGHTUNPLATED" : "UNPLATED";
        want.QualifierValues["Theme"] = light ? "Light" : "Dark";
        want.QualifierValues["Contrast"] = "Standard";
        var map = resources.MainResourceMap;
        var found = map.TryGetValue("Files/" + logo.Replace('\\', '/'), want);
        string? file = found?.ValueAsString;
        // These use each other's memory without holding on to it. Cleaned up during the search, they would take the whole program down.
        GC.KeepAlive(found);
        GC.KeepAlive(map);
        GC.KeepAlive(want);
        GC.KeepAlive(resources);
        return file == null ? null : Path.Combine(folder, file);
    }

    static async Task<byte[]> Load(string file, int pixels)
    {
        using var stream = File.OpenRead(file).AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var size = new BitmapTransform { ScaledWidth = (uint)pixels, ScaledHeight = (uint)pixels, InterpolationMode = BitmapInterpolationMode.Fant };
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, size, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        return data.DetachPixelData();
    }

    static unsafe byte[]? Drawn(IShellItem2 item, int pixels)
    {
        HBITMAP bitmap;
        try { ((IShellItemImageFactory)item).GetImage(new SIZE(pixels, pixels), SIIGBF.SIIGBF_ICONONLY, &bitmap); }
        catch (COMException) { return null; }
        var info = new BITMAPINFO { bmiHeader = { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = pixels, biHeight = -pixels, biPlanes = 1, biBitCount = 32 } };
        var bits = new byte[pixels * pixels * 4];
        var screen = PInvoke.GetDC(default);
        fixed (byte* first = bits) PInvoke.GetDIBits(screen, bitmap, 0, (uint)pixels, first, &info, DIB_USAGE.DIB_RGB_COLORS);
        PInvoke.ReleaseDC(default, screen);
        PInvoke.DeleteObject(bitmap);
        Premultiply(bits);
        return bits;
    }

    /// Windows gives icons with their full colours at see-through edges, and WinUI expects them dimmed. Without this every icon gets a bright, rough outline.
    public static void Premultiply(byte[] bits)
    {
        bool solid = true, dimmed = true;
        for (int i = 0; i < bits.Length; i += 4)
        {
            solid &= bits[i + 3] == 0; // an old icon without transparency
            dimmed &= Math.Max(bits[i], Math.Max(bits[i + 1], bits[i + 2])) <= bits[i + 3];
        }
        for (int i = 0; i < bits.Length; i++)
            if (i % 4 == 3) { if (solid) bits[i] = 255; }
            else if (!solid && !dimmed) bits[i] = (byte)((bits[i] * bits[i | 3] + 127) / 255);
    }

    public static WriteableBitmap Picture(byte[] bits, int width, int height)
    {
        var picture = new WriteableBitmap(width, height);
        bits.CopyTo(picture.PixelBuffer);
        picture.Invalidate();
        return picture;
    }

    public static void Activate(HWND window)
    {
        if (PInvoke.IsIconic(window)) PInvoke.ShowWindow(window, SHOW_WINDOW_CMD.SW_RESTORE);
        PInvoke.SetForegroundWindow(window);
    }

    /// The front window, or the one it belongs to (a dialog counts as its app).
    public static HWND Front()
    {
        var window = PInvoke.GetForegroundWindow();
        while (PInvoke.GetWindow(window, GET_WINDOW_CMD.GW_OWNER) is { IsNull: false } owner) window = owner;
        return window;
    }

    /// Starts the app like the Start menu does. A program that isn't in the Start menu is started from its file.
    public static Task Launch(string id) => Task.Run(() =>
    {
        foreach (string target in Path.IsPathRooted(id) ? new[] { id } : [@"shell:AppsFolder\" + id, Key(id)])
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); return; }
            catch (System.ComponentModel.Win32Exception) { } // not there, or the user said no
    });
}

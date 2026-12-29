// Everything that talks to Windows directly.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static class Native
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct APPBARDATA { public int Size; public IntPtr Window; public int Callback; public int Edge; public RECT Rect; public IntPtr Param; }
    [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid Format; public int Id; }
    [StructLayout(LayoutKind.Sequential)] struct PROPVARIANT { public short Type; public short A, B, C; public IntPtr Value; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFO { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, X, Y, Used, Important; public int Colors; }

    public delegate bool EnumProc(IntPtr window, IntPtr param);
    public delegate void EventProc(IntPtr hook, uint evt, IntPtr window, int obj, int child, uint thread, uint time);

    [DllImport("shell32")] public static extern IntPtr SHAppBarMessage(int message, ref APPBARDATA data);
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHCreateItemFromParsingName(string path, IntPtr bind, ref Guid iid, out IShellItemImageFactory item);
    [DllImport("shell32")] static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid iid, out IPropertyStore store);
    [DllImport("ole32")] static extern int PropVariantClear(ref PROPVARIANT value);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr handle);
    [DllImport("gdi32")] static extern int GetDIBits(IntPtr dc, IntPtr bitmap, int start, int lines, byte[] bits, ref BITMAPINFO info, int usage);
    [DllImport("user32")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("kernel32")] static extern IntPtr OpenProcess(int access, bool inherit, int id);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern int GetApplicationUserModelId(IntPtr process, ref int length, StringBuilder id);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int length);

    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string name);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc proc, IntPtr param);
    [DllImport("user32")] public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32")] public static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern IntPtr GetWindow(IntPtr window, int command);
    [DllImport("user32")] static extern int GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int max);
    [DllImport("user32")] public static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32")] public static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32")] public static extern bool PostMessage(IntPtr window, int message, IntPtr w, IntPtr l);
    [DllImport("user32")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, EventProc proc, int process, int thread, int flags);
    [DllImport("user32")] public static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32")] static extern void keybd_event(byte key, byte scan, int flags, IntPtr extra);

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore { void GetCount(out int count); void GetAt(int index, out PROPERTYKEY key); [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value); }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr bitmap); }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem { void BindToHandler(); void GetParent(); [PreserveSig] int GetDisplayName(int kind, [MarshalAs(UnmanagedType.LPWStr)] out string name); }

    public const int WindowsKey = 0x5B;

    /// Presses the Windows key, alone or with another key.
    public static void PressWindows(byte key)
    {
        keybd_event(WindowsKey, 0, 1, IntPtr.Zero);
        if (key != 0) { keybd_event(key, 0, 0, IntPtr.Zero); keybd_event(key, 0, 2, IntPtr.Zero); }
        keybd_event(WindowsKey, 0, 3, IntPtr.Zero);
    }

    /// Windows that belong on a taskbar, front-most first.
    public static List<IntPtr> AppWindows()
    {
        var found = new List<IntPtr>();
        int self = System.Diagnostics.Process.GetCurrentProcess().Id;
        EnumWindows((window, param) =>
        {
            if (!IsWindowVisible(window)) return true;
            int style = GetWindowLong(window, -20);
            bool wanted = (style & 0x40000) != 0 || ((style & 0x80) == 0 && GetWindow(window, 4) == IntPtr.Zero); // app window, or no owner and not a tool window
            int cloaked, process;
            DwmGetWindowAttribute(window, 14, out cloaked, 4);
            GetWindowThreadProcessId(window, out process);
            if (wanted && cloaked == 0 && process != self && Title(window) != "") found.Add(window);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static string Title(IntPtr window)
    {
        var text = new StringBuilder(256);
        GetWindowText(window, text, text.Capacity);
        return text.ToString();
    }

    /// What groups windows into one icon: the app's own id if Windows knows it, else the path of its program.
    public static string AppId(IntPtr window)
    {
        string id = null;
        IPropertyStore store;
        Guid iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(window, ref iid, out store) == 0)
        {
            var key = new PROPERTYKEY { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
            PROPVARIANT value;
            if (store.GetValue(ref key, out value) == 0)
            {
                if (value.Type == 31) id = Marshal.PtrToStringUni(value.Value);
                PropVariantClear(ref value);
            }
            Marshal.ReleaseComObject(store);
        }
        if (Known(id)) return id;

        int pid;
        GetWindowThreadProcessId(window, out pid);
        IntPtr process = OpenProcess(0x1000, false, pid);
        if (process == IntPtr.Zero) return null;
        try
        {
            var text = new StringBuilder(1024);
            int length = text.Capacity;
            if (GetApplicationUserModelId(process, ref length, text) == 0 && Known(text.ToString())) return text.ToString();
            length = text.Capacity;
            if (!QueryFullProcessImageName(process, 0, text, ref length)) return null;
            // File Explorer's windows don't say which app they belong to.
            return string.Equals(text.ToString(), ExplorerPath, StringComparison.OrdinalIgnoreCase) ? "Microsoft.Windows.Explorer" : text.ToString();
        }
        finally { CloseHandle(process); }
    }

    static readonly string ExplorerPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
    static readonly Dictionary<string, bool> known = new Dictionary<string, bool>();
    static bool Known(string id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        bool result;
        if (!known.TryGetValue(id, out result))
        {
            IShellItemImageFactory item;
            Guid iid = typeof(IShellItemImageFactory).GUID;
            known[id] = result = SHCreateItemFromParsingName(ShellPath(id), IntPtr.Zero, ref iid, out item) == 0;
        }
        return result;
    }

    public static bool IsPath(string id) { return id.Contains(":\\"); }
    public static string ShellPath(string id) { return IsPath(id) ? id : "shell:AppsFolder\\" + id; }

    public static string DisplayName(string id)
    {
        IShellItemImageFactory item;
        Guid iid = typeof(IShellItemImageFactory).GUID;
        string name;
        if (SHCreateItemFromParsingName(ShellPath(id), IntPtr.Zero, ref iid, out item) != 0) return null;
        return ((IShellItem)item).GetDisplayName(0, out name) == 0 ? name : null;
    }

    public static ImageSource Icon(string id, int pixels)
    {
        IShellItemImageFactory item;
        Guid iid = typeof(IShellItemImageFactory).GUID;
        IntPtr bitmap;
        if (SHCreateItemFromParsingName(ShellPath(id), IntPtr.Zero, ref iid, out item) != 0) return null;
        if (item.GetImage(new SIZE { Width = pixels, Height = pixels }, 4, out bitmap) != 0) return null; // 4 = icon only, no preview
        IntPtr dc = GetDC(IntPtr.Zero);
        try
        {
            // Read the pixels ourselves: WPF's own conversion gets see-through edges wrong.
            var info = new BITMAPINFO { Size = 40, Width = pixels, Height = -pixels, Planes = 1, Bits = 32 };
            var bits = new byte[pixels * pixels * 4];
            if (GetDIBits(dc, bitmap, 0, pixels, bits, ref info, 0) == 0) return null;
            var image = BitmapSource.Create(pixels, pixels, 96, 96, PixelFormats.Pbgra32, null, bits, pixels * 4);
            image.Freeze();
            return image;
        }
        finally { ReleaseDC(IntPtr.Zero, dc); DeleteObject(bitmap); }
    }

    public static void Activate(IntPtr window)
    {
        if (IsIconic(window)) ShowWindow(window, 9);
        SetForegroundWindow(window);
    }

    /// Volume from 0 to 1, 0 when muted, or -1 without a sound device.
    public static float Volume()
    {
        IMMDevice device = null;
        object volume = null;
        var devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            Guid iid = typeof(IAudioEndpointVolume).GUID;
            if (devices.GetDefaultAudioEndpoint(0, 1, out device) != 0 || device.Activate(ref iid, 23, IntPtr.Zero, out volume) != 0) return -1;
            float level;
            int muted;
            ((IAudioEndpointVolume)volume).GetMasterVolumeLevelScalar(out level);
            ((IAudioEndpointVolume)volume).GetMute(out muted);
            return muted != 0 ? 0 : level;
        }
        finally
        {
            if (volume != null) Marshal.ReleaseComObject(volume);
            if (device != null) Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(devices);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator { void EnumAudioEndpoints(); [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device); }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice { [PreserveSig] int Activate(ref Guid iid, int context, IntPtr param, [MarshalAs(UnmanagedType.IUnknown)] out object result); }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume // the unused entries keep the used ones in the right place
    {
        void A(); void B(); void C(); void D(); void E(); void F();
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        void G(); void H(); void I(); void J(); void K();
        [PreserveSig] int GetMute(out int muted);
    }
}

/// The normal Windows taskbar.
static class Taskbar
{
    // ponytail: main screen only; other screens keep their own taskbar until the dock supports them.
    public static IntPtr Window { get { return Native.FindWindow("Shell_TrayWnd", null); } }

    public static int State()
    {
        var data = Data();
        return (int)Native.SHAppBarMessage(4, ref data);
    }

    static void SetState(int state)
    {
        var data = Data();
        data.Param = (IntPtr)state;
        Native.SHAppBarMessage(10, ref data);
    }

    static Native.APPBARDATA Data()
    {
        return new Native.APPBARDATA { Size = Marshal.SizeOf(typeof(Native.APPBARDATA)), Window = Window };
    }

    /// Auto-hide first, so that Windows gives its space back.
    public static void Hide() { SetState(1); Native.ShowWindow(Window, 0); }

    public static void Restore(int state) { SetState(state); Native.ShowWindow(Window, 5); }
}

using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.System.DataExchange;
using Windows.Win32.UI.WindowsAndMessaging;

namespace FloatingDesktop;

/// The icons that apps put near the clock. Windows hands them to whichever window called "Shell_TrayWnd" is in front, so this keeps an invisible one
/// in front of the taskbar's, copies the icons that arrive and passes everything on. The taskbar goes on as if nothing were in between.
static unsafe class Tray
{
    public sealed class Item
    {
        public HWND Owner;
        public uint Id, Message, Version;
        public Guid Guid;
        public string Tip = "", Name = ""; // Name: the same every time the app runs, to remember where the user put it
        public bool Hidden, OwnLabel, Met; // OwnLabel: the app shows a label of its own. Met: the app has said how it wants to hear about clicks
        public byte[] Pixels = [];
        public int Width, Height;
        public RECT Place; // on the screen, for apps that open something next to their icon
        internal bool Is(uint owner, uint id, Guid guid) => guid != default && Guid != default ? guid == Guid : (uint)(nint)Owner.Value == owner && Id == id;
    }

    /// What an app sends: the same layout from 32-bit and 64-bit programs.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct Sent
    {
        public uint Magic, What, Size, Owner, Id, Flags, Message, Icon;
        public fixed char Tip[128];
        public uint State, StateMask;
        public fixed char Info[256];
        public uint Version;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid Guid;
        public uint BalloonIcon;
    }

    /// The question where an icon is: its top left corner (1) or its size (2).
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct Asked { public uint Magic, What, Size, Padding, Owner, Id; public Guid Guid; }

    /// SHAppBarMessage: where the taskbar is, or a program that wants a strip of the screen for itself. The answer comes back in shared memory.
    [StructLayout(LayoutKind.Sequential)]
    struct BarRequest { public BarData Data; public uint What; public ulong Shared; public uint Process; }
    struct BarData { public uint Size, Window, Message, Edge; public RECT Place; public long More; }

    /// The shared memory was meant for the process of this window, so the taskbar gets a copy that it can open.
    static LRESULT PassOn(HWND window, WPARAM from, BarRequest request)
    {
        if (request.What == PInvoke.ABM_GETSTATE) return default; // it hides itself only for us
        uint self = (uint)Environment.ProcessId, other;
        PInvoke.GetWindowThreadProcessId(Taskbar.Window, &other);
        var parcel = new COPYDATASTRUCT { cbData = (uint)sizeof(BarRequest), lpData = &request };
        if (request.Shared == 0) return PInvoke.SendMessage(Taskbar.Window, PInvoke.WM_COPYDATA, from, new((nint)(&parcel)));

        var given = new HANDLE((void*)request.Shared);
        var theirs = (BarData*)PInvoke.SHLockShared(given, self);
        if (theirs == null) return default;
        if (request.What == PInvoke.ABM_GETTASKBARPOS) // for programs the top bar is the taskbar, and they open their panels next to it
        {
            (theirs->Edge, theirs->Place) = (PInvoke.ABE_TOP, new(0, 0, PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN), Panels.BarBottom));
            PInvoke.SHUnlockShared(theirs);
            return new(1);
        }
        var copy = PInvoke.SHAllocShared(theirs, (uint)sizeof(BarData), other);
        if (request.Process == self) request.Process = other;
        request.Shared = (ulong)copy.Value;
        var answer = PInvoke.SendMessage(Taskbar.Window, PInvoke.WM_COPYDATA, from, new((nint)(&parcel)));
        if (PInvoke.SHLockShared(copy, other) is var result && result != null)
        {
            *theirs = *(BarData*)result;
            PInvoke.SHUnlockShared(result);
        }
        PInvoke.SHUnlockShared(theirs);
        PInvoke.SHFreeShared(copy, other);
        return answer;
    }

    const uint Add = 0, Modify = 1, Delete = 2, SetVersion = 4; // What
    const uint HasMessage = 1, HasIcon = 2, HasTip = 4, HasState = 8, HasGuid = 32, ShowTip = 128; // Flags

    // Windows shows these itself, as the network, volume and battery icons.
    static readonly HashSet<Guid> own = [new("7820AE73-23E3-4229-82C1-E41CB67D5B9C"), new("7820AE74-23E3-4229-82C1-E41CB67D5B9C"), new("7820AE75-23E3-4229-82C1-E41CB67D5B9C"), new("7820AE76-23E3-4229-82C1-E41CB67D5B9C")];

    static readonly WNDPROC onMessage = OnMessage; // kept here so that it is not cleaned up while Windows still calls it
    static readonly List<Item> items = []; // locked: this runs on a thread of its own, because apps wait for the answer
    static readonly uint TaskbarCreated = PInvoke.RegisterWindowMessage("TaskbarCreated");
    static Action changed = () => { };
    static int ticks;

    public static HWND Window { get; private set; }

    /// Oldest first.
    public static Item[] Items { get { lock (items) return [.. items.Where(item => !item.Hidden && item.Pixels.Length > 0)]; } }

    public static void Start(Action onChange)
    {
        changed = onChange;
        using var ready = new ManualResetEventSlim();
        new Thread(() =>
        {
            fixed (char* name = "Shell_TrayWnd")
            {
                PInvoke.RegisterClass(new WNDCLASSW { lpfnWndProc = onMessage, lpszClassName = name });
                Window = PInvoke.CreateWindowEx(WINDOW_EX_STYLE.WS_EX_TOPMOST | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW, name, null, WINDOW_STYLE.WS_POPUP, 0, 0, 0, 0, default, default, default, null);
            }
            GoInFront();
            PInvoke.SetTimer(Window, 1, 100, null);
            PInvoke.SendNotifyMessage(HWND.HWND_BROADCAST, TaskbarCreated, 0, 0); // apps answer this by sending their icons again
            ready.Set();
            while (PInvoke.GetMessage(out MSG message, default, 0, 0) > 0) PInvoke.DispatchMessage(message);
        }) { IsBackground = true, Name = "Tray" }.Start();
        ready.Wait();
    }

    // What other programs look up on the taskbar's window: where its buttons are (for progress bars on them), and how large its icons should be.
    static readonly string[] notes = ["TaskbandHWND", "TaskbarDPI_NotificationArea", "TaskbarDPI_Deskband", "TaskbarDPI_AllTaskbars", "TaskbarMonitor", "TaskbarVisible", "IsAutoHideEnabled"];

    /// First among the windows of this name, where the top bar is, and with the same notes as the taskbar's.
    public static void GoInFront()
    {
        var taskbar = Taskbar.Window;
        foreach (string note in notes)
            fixed (char* name = note)
                if (PInvoke.GetProp(taskbar, name) is { IsNull: false } value) PInvoke.SetProp(Window, name, value);
        PInvoke.SetWindowPos(Window, HWND.HWND_TOPMOST, 0, 0, PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN), Panels.BarBottom, SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
    }

    static LRESULT OnMessage(HWND window, uint message, WPARAM w, LPARAM l)
    {
        if (message == PInvoke.WM_COPYDATA)
        {
            var parcel = (COPYDATASTRUCT*)l.Value;
            if (parcel->dwData == 3 && parcel->cbData >= sizeof(Asked) && Where(*(Asked*)parcel->lpData) is { } where) return where;
            var answer = parcel->dwData == 0 && parcel->cbData == sizeof(BarRequest) ? PassOn(window, w, *(BarRequest*)parcel->lpData) : PInvoke.SendMessage(Taskbar.Window, message, w, l);
            return parcel->dwData == 1 && parcel->cbData >= sizeof(Sent) ? new(Take((Sent*)parcel->lpData, answer.Value != 0) ? 1 : 0) : answer;
        }
        if (message is PInvoke.WM_COMMAND or >= PInvoke.WM_USER and < 0xC000) return PInvoke.SendMessage(Taskbar.Window, message, w, l);
        if (message == PInvoke.WM_WINDOWPOSCHANGING) ((WINDOWPOS*)l.Value)->flags &= ~SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW; // some programs show the taskbar, and find this window. It would lie over the top bar and take its clicks.
        if (message == TaskbarCreated) GoInFront(); // Explorer restarted
        if (message == PInvoke.WM_TIMER)
        {
            if (PInvoke.FindWindow("Shell_TrayWnd", null) != Window || ticks++ % 20 == 0) GoInFront();
            int gone;
            lock (items) gone = items.RemoveAll(item => !PInvoke.IsWindow(item.Owner)); // an app that ended without taking its icon away
            if (gone > 0) changed();
            return default;
        }
        return PInvoke.DefWindowProc(window, message, w, l);
    }

    /// known: what the taskbar answered. Returns what the app gets to hear.
    static bool Take(Sent* sent, bool known)
    {
        const uint magic = 0x34753423;
        if (sent->Magic != magic || sent->What is not (Add or Modify or Delete or SetVersion)) return known;
        var guid = (sent->Flags & HasGuid) != 0 ? sent->Guid : default;
        if (own.Contains(guid)) return known;
        lock (items)
        {
            var item = items.Find(item => item.Is(sent->Owner, sent->Id, guid));
            if (sent->What == Delete)
            {
                if (item == null) return known;
                items.Remove(item);
                changed();
                return true;
            }
            if (sent->What == SetVersion)
            {
                if (item == null) return known;
                item.Version = sent->Version;
                return true;
            }
            if (item == null)
            {
                if (sent->What == Modify && !known) return false;
                items.Add(item = new Item { Id = sent->Id, Guid = guid });
            }
            item.Owner = new((void*)sent->Owner);
            uint process;
            PInvoke.GetWindowThreadProcessId(item.Owner, &process);
            AppPanels.Watch(process);
            if (item.Name == "") item.Name = NameOf(process) + (guid != default ? guid : sent->Id);
            if ((sent->Flags & HasMessage) != 0) item.Message = sent->Message;
            if ((sent->Flags & HasTip) != 0) { item.Tip = Text(sent->Tip, 128); item.OwnLabel = item.Version == 4 && (sent->Flags & ShowTip) == 0; }
            if ((sent->Flags & HasState) != 0 && (sent->StateMask & 1) != 0) item.Hidden = (sent->State & 1) != 0;
            if ((sent->Flags & HasIcon) != 0) Copy(new((void*)sent->Icon), item); // now, because the app may throw its icon away right after this
            changed();
            // The taskbar refuses an icon that it already has, but the app should know that it worked.
            // One that was there before this started only sends a change. When that fails, it adds its icon again, with everything there is to know.
            item.Met |= sent->What == Add || item.Message != 0;
            return item.Met && (known || sent->What == Add);
        }
    }

    static string NameOf(uint process)
    {
        try { return System.Diagnostics.Process.GetProcessById((int)process).ProcessName + " "; }
        catch (ArgumentException) { return ""; }
    }

    static string Text(char* text, int most)
    {
        int length = 0;
        while (length < most && text[length] != 0) length++;
        return new(text, 0, length);
    }

    static LRESULT? Where(Asked asked)
    {
        lock (items)
            return items.Find(item => item.Is(asked.Owner, asked.Id, asked.Guid)) is { Place: { IsEmpty: false } place }
                ? new LRESULT(asked.What == 1 ? place.top << 16 | place.left & 0xFFFF : place.Height << 16 | place.Width) : null;
    }

    static void Copy(HICON icon, Item item)
    {
        if (Pixels(icon) is { } copy) (item.Pixels, item.Width, item.Height) = copy;
    }

    public static (byte[], int Width, int Height)? Pixels(HICON icon)
    {
        ICONINFO parts;
        if (icon.IsNull || !PInvoke.GetIconInfo(icon, &parts)) return null;
        BITMAP size;
        PInvoke.GetObject(new HGDIOBJ(parts.hbmMask.Value), sizeof(BITMAP), &size);
        PInvoke.DeleteObject(parts.hbmMask);
        if (parts.hbmColor.IsNull) size.bmHeight /= 2; else PInvoke.DeleteObject(parts.hbmColor); // black and white icons keep both halves in one picture
        if (size.bmWidth is < 1 or > 256 || size.bmHeight is < 1 or > 256) return null;

        var picture = Draw(icon, size.bmWidth, size.bmHeight, DI_FLAGS.DI_NORMAL);
        if (!Enumerable.Range(0, picture.Length / 4).Any(i => picture[i * 4 + 3] != 0)) // an old icon: what is see-through is in a picture of its own
        {
            var mask = Draw(icon, size.bmWidth, size.bmHeight, DI_FLAGS.DI_MASK);
            for (int i = 0; i < picture.Length; i += 4)
                if (mask[i] == 0) picture[i + 3] = 255; else picture[i] = picture[i + 1] = picture[i + 2] = 0;
        }
        return (picture, size.bmWidth, size.bmHeight);
    }

    static byte[] Draw(HICON icon, int width, int height, DI_FLAGS what)
    {
        var info = new BITMAPINFO { bmiHeader = { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 } };
        void* bits;
        var memory = PInvoke.CreateCompatibleDC(default);
        var sheet = PInvoke.CreateDIBSection(memory, &info, DIB_USAGE.DIB_RGB_COLORS, &bits, default, 0);
        var old = PInvoke.SelectObject(memory, new HGDIOBJ(sheet.Value));
        PInvoke.DrawIconEx(memory, 0, 0, icon, width, height, 0, default, what);
        var pixels = new Span<byte>(bits, width * height * 4).ToArray();
        PInvoke.SelectObject(memory, old);
        PInvoke.DeleteObject(new HGDIOBJ(sheet.Value));
        PInvoke.DeleteDC(memory);
        return pixels;
    }

    /// An icon in a single shade of grey is a symbol, like Windows' own ones, and can take the colour of the text next to it.
    public static bool IsSymbol(byte[] pixels)
    {
        int darkest = 255, brightest = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int alpha = pixels[i + 3];
            if (alpha < 128) continue;
            int low = Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2])) * 255 / alpha, high = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) * 255 / alpha;
            if (high - low > 24) return false;
            if (alpha < 240) continue; // some programs draw soft edges too dark
            (darkest, brightest) = (Math.Min(darkest, low), Math.Max(brightest, high));
        }
        return brightest - darkest < 48;
    }

    public static byte[] Coloured(byte[] pixels, bool light)
    {
        var picture = new byte[pixels.Length]; // black for a light wallpaper
        for (int i = 0; i < pixels.Length; i++)
            picture[i] = light ? (byte)(i % 4 == 3 ? pixels[i] * 0.89 : 0) : pixels[i | 3];
        return picture;
    }

    public const uint Select = 0x400, PopupOpen = 0x406, PopupClose = 0x407; // NIN_*

    /// The icon that was clicked last.
    public static Item? Clicked { get; private set; }
    static long clickedAt;

    /// Whether something that a program opens now is the answer to a click on its icon.
    public static bool Answers(Item icon) => icon == Clicked && Environment.TickCount64 - clickedAt < 3000;

    /// A program's icon: if it has more than one, the one that was clicked.
    public static Item? IconOf(uint process)
    {
        bool Has(Item item)
        {
            uint owner;
            PInvoke.GetWindowThreadProcessId(item.Owner, &owner);
            return owner == process;
        }
        if (Clicked is { } clicked && Has(clicked)) return clicked;
        lock (items) return items.Find(item => !item.Hidden && Has(item));
    }

    /// Tells the app what the mouse did on its icon, the way the taskbar would.
    public static void Tell(Item item, params uint[] events)
    {
        uint process;
        PInvoke.GetWindowThreadProcessId(item.Owner, &process);
        PInvoke.AllowSetForegroundWindow(process); // so that its menu or window can come to the front
        if (events[^1] != PInvoke.WM_MOUSEMOVE && events[^1] is not (PopupOpen or PopupClose))
            (Clicked, clickedAt) = (item, Environment.TickCount64);
        PInvoke.GetCursorPos(out var at);
        at.Y = Panels.BarBottom; // where its menu should start
        foreach (uint what in events)
        {
            if (what is Select or PInvoke.WM_CONTEXTMENU && item.Version < 3) continue;
            if (item.Version == 4) PInvoke.PostMessage(item.Owner, item.Message, new((nuint)(uint)(at.Y << 16 | at.X & 0xFFFF)), new(unchecked((int)(item.Id << 16 | what))));
            else PInvoke.PostMessage(item.Owner, item.Message, new(item.Id), new((nint)what));
        }
    }
}

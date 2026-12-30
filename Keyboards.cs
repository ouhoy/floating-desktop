using System.Globalization;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.TextServices;

namespace FloatingDesktop;

/// The keyboard languages the user has set up in Windows. Its own list of them only opens next to the taskbar.
static unsafe class Keyboards
{
    /// Language: "English (United States)". Keys: "US", which says more when there are two for one language.
    public record Keyboard(string Language, string Keys, string Sign, Action Use);

    public static List<Keyboard> All()
    {
        var found = new List<Keyboard>();
        var switcher = Activator.CreateInstance(Type.GetTypeFromCLSID(PInvoke.CLSID_TF_InputProcessorProfiles)!)!;
        ((ITfInputProcessorProfileMgr)switcher).EnumProfiles(0, out var list);
        TF_INPUTPROCESSORPROFILE one;
        while (true)
        {
            list.Next(1, &one, out uint got);
            if (got != 1) return found;
            if ((one.dwFlags & PInvoke.TF_IPP_FLAG_ENABLED) == 0 || one.catid != PInvoke.GUID_TFCAT_TIP_KEYBOARD) continue;
            var it = one;
            var language = Culture(it.langid);
            found.Add(new(language.DisplayName, Keys(switcher, it), Sign(language), () => Use(it)));
        }
    }

    /// Languages without a number of their own, such as English (Germany), get one from Windows that only this PC knows.
    static CultureInfo Culture(ushort id)
    {
        try { return CultureInfo.GetCultureInfo(id); }
        catch (CultureNotFoundException)
        {
            var name = new char[85];
            return CultureInfo.GetCultureInfo(new string(name, 0, Math.Max(0, PInvoke.LCIDToLocaleName(id, name, 0) - 1))); // it counts the zero at the end
        }
    }

    /// For every program, as Windows' own list does it.
    static void Use(TF_INPUTPROCESSORPROFILE it) =>
        ((ITfInputProcessorProfileMgr)Activator.CreateInstance(Type.GetTypeFromCLSID(PInvoke.CLSID_TF_InputProcessorProfiles)!)!)
            .ActivateProfile(it.dwProfileType, it.langid, &it.clsid, &it.guidProfile, it.hkl, PInvoke.TF_IPPMF_FORSESSION | PInvoke.TF_IPPMF_DONTCARECURRENTINPUTLANGUAGE);

    static string Keys(object switcher, TF_INPUTPROCESSORPROFILE it)
    {
        if (it.dwProfileType == PInvoke.TF_PROFILETYPE_INPUTPROCESSOR)
        {
            ((ITfInputProcessorProfiles)switcher).GetLanguageProfileDescription(it.clsid, it.langid, it.guidProfile, out var name);
            return name.ToString() ?? "";
        }
        // The upper half of a keyboard's number is the language it was made for, or F and the number it has in this list.
        const string all = @"SYSTEM\CurrentControlSet\Control\Keyboard Layouts";
        uint keys = (uint)(nint)it.hkl.Value >> 16;
        using var list = Registry.LocalMachine.OpenSubKey(all);
        string? name2 = (keys & 0xF000) == 0xF000 ? list?.GetSubKeyNames().FirstOrDefault(name => Text(name, "Layout Id") is { } id && Convert.ToUInt32(id, 16) == (keys & 0xFFF)) : keys.ToString("x8");
        return name2 == null ? "" : Text(name2, "Layout Text") ?? "";

        static string? Text(string name, string what) => Registry.GetValue($@"HKEY_LOCAL_MACHINE\{all}\{name}", what, null) as string;
    }

    /// As short as on a Mac: "A" for English, "FR" for French, and languages with a script of their own show that.
    public static string Sign(CultureInfo language) => language.TwoLetterISOLanguageName switch
    {
        "en" => "A", "ar" => "\u0639", "fa" => "\u0641\u0627", "he" => "\u05D0", "ru" => "\u042F", "uk" => "\u0423\u041A", "el" => "\u0395\u039B", "ja" => "\u3042", "ko" => "\uD55C", "zh" => "\u4E2D",
        var other => other.ToUpperInvariant(),
    };
}

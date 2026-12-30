using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace FloatingDesktop;

/// Finds newer releases on GitHub, and puts them in this app's place.
static class Update
{
    public const string Page = "https://github.com/ouhoy/floating-desktop/releases/latest";
    const string Data = "https://api.github.com/repos/ouhoy/floating-desktop/releases/latest";
    static readonly HttpClient web = new() { Timeout = TimeSpan.FromMinutes(10), DefaultRequestHeaders = { { "User-Agent", "FloatingDesktop" } } };
    static readonly string exe = Environment.ProcessPath!, old = exe + ".old", fresh = exe + ".new";
    static JsonElement release;
    static DateTime last;

    public static readonly Version Current = typeof(Update).Assembly.GetName().Version!;
    /// The newer version that is there, if any.
    public static Version? Found { get; private set; }

    /// The version in a release's tag, such as v1.3, if it is newer than this one.
    public static Version? Newer(string? tag, Version current) => Version.TryParse(tag?.TrimStart('v'), out var version) && version > current ? version : null;

    /// Asks GitHub for the newest release, by itself at most every few hours. Returns whether it is known now.
    public static async Task<bool> Check(bool now)
    {
        if (!now && DateTime.UtcNow - last < TimeSpan.FromHours(6)) return true;
        try
        {
            using var latest = JsonDocument.Parse(await web.GetStringAsync(Data));
            release = latest.RootElement.Clone();
            last = DateTime.UtcNow;
            Found = Newer(release.GetProperty("tag_name").GetString(), Current);
            return true;
        }
        catch (Exception problem) when (problem is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException) { return false; }
    }

    /// Puts the new version in this app's place. Starting again is up to the caller.
    public static async Task Install(Action<double> progress)
    {
        string name = $"FloatingDesktop-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}.exe";
        var file = release.GetProperty("assets").EnumerateArray().First(asset => asset.GetProperty("name").GetString() == name);
        using var answer = await web.GetAsync(file.GetProperty("browser_download_url").GetString(), HttpCompletionOption.ResponseHeadersRead);
        answer.EnsureSuccessStatusCode();
        var bytes = new byte[file.GetProperty("size").GetInt32()];
        await using (var from = await answer.Content.ReadAsStreamAsync())
            for (int have = 0, got; have < bytes.Length; have += got)
            {
                if ((got = await from.ReadAsync(bytes.AsMemory(have, Math.Min(1 << 18, bytes.Length - have)))) == 0) throw new InvalidDataException("the download ended early");
                progress((double)(have + got) / bytes.Length);
            }
        if ("sha256:" + Convert.ToHexStringLower(await Task.Run(() => SHA256.HashData(bytes))) != file.GetProperty("digest").GetString()) throw new InvalidDataException("the download is damaged");
        await File.WriteAllBytesAsync(fresh, bytes);
        File.Move(exe, old, true); // Windows lets a running program be renamed, but not replaced
        try { File.Move(fresh, exe); }
        catch { File.Move(old, exe, true); throw; }
    }

    /// The version before an update, once it has ended.
    public static async void CleanUp()
    {
        for (int i = 0; i < 20 && File.Exists(old); i++)
        {
            try { File.Delete(old); }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException) { await Task.Delay(1000); }
        }
    }
}

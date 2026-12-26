// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AmericasLauncher.Services;

/// <summary>A Steam game found on this PC: its app ID, the name Steam shows, and the art Steam keeps for it ("" when none).</summary>
internal sealed record SteamGame(string AppId, string Name, string Hero, string Header);

/// <summary>
/// Finds the Steam game an exe belongs to, from what Steam keeps on this PC; nothing goes over the network.
/// <list type="bullet">
/// <item>Steam's own folder comes from HKCU\Software\Valve\Steam\SteamPath;</item>
/// <item>its libraries from steamapps\libraryfolders.vdf (Steam's folder is one of them);</item>
/// <item>a game is installed in &lt;library&gt;\steamapps\common\&lt;installdir&gt;, and the library's
/// appmanifest_&lt;appid&gt;.acf with that installdir names it;</item>
/// <item>its art is in appcache\librarycache\&lt;appid&gt;\, directly or in a folder per picture named by its hash
/// (older Steam: appcache\librarycache\&lt;appid&gt;_*.jpg).</item>
/// </list>
/// </summary>
internal static partial class SteamLibrary
{
    // A manifest or library list is a few kilobytes; anything far larger is not one.
    private const long MaxFileBytes = 1 << 20;

    [GeneratedRegex("\"(?<key>[^\"\\\\]+)\"\\s+\"(?<value>(?:[^\"\\\\]|\\\\.)*)\"")]
    private static partial Regex KeyValue();

    /// <summary>Steam's folder from the registry, or null when Steam is not installed.</summary>
    public static string? Root()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            return key?.GetValue("SteamPath") is string path && path.Length > 0 ? Path.GetFullPath(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { return null; }
    }

    /// <summary>The Steam game the exe is part of, or null. <paramref name="steamRoot"/> defaults to Steam's folder from the registry.</summary>
    public static SteamGame? Find(string exe, string? steamRoot = null)
    {
        if (string.IsNullOrWhiteSpace(exe) || (steamRoot ?? Root()) is not { } root) return null;
        string full;
        try { full = Path.GetFullPath(exe); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }

        foreach (var library in Libraries(root))
        {
            var common = Path.Combine(library, "steamapps", "common") + Path.DirectorySeparatorChar;
            if (!full.StartsWith(common, StringComparison.OrdinalIgnoreCase)) continue;
            var installDir = full[common.Length..].Split(Path.DirectorySeparatorChar)[0];
            if (installDir.Length == 0) continue;
            if (Manifest(Path.Combine(library, "steamapps"), installDir) is not var (appId, name)) continue;
            return new SteamGame(appId, name, Art(root, appId, "library_hero"), Art(root, appId, "header"));
        }
        return null;
    }

    /// <summary>Steam's folder and every library libraryfolders.vdf lists, each once.</summary>
    internal static List<string> Libraries(string root)
    {
        var libraries = new List<string>();
        void Add(string path)
        {
            try { path = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return; }
            if (!libraries.Contains(path, StringComparer.OrdinalIgnoreCase)) libraries.Add(path);
        }
        Add(root);
        foreach (var (key, value) in Pairs(Path.Combine(root, "steamapps", "libraryfolders.vdf")))
            if (key.Equals("path", StringComparison.OrdinalIgnoreCase)) Add(value);
        return libraries;
    }

    /// <summary>The app ID and name of the manifest in <paramref name="steamapps"/> whose installdir is <paramref name="installDir"/>.</summary>
    private static (string AppId, string Name)? Manifest(string steamapps, string installDir)
    {
        string[] manifests;
        try { manifests = Directory.GetFiles(steamapps, "appmanifest_*.acf"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        foreach (var file in manifests)
        {
            string appId = "", name = "", dir = "";
            foreach (var (key, value) in Pairs(file))
            {
                if (appId.Length == 0 && key.Equals("appid", StringComparison.OrdinalIgnoreCase)) appId = value;
                else if (name.Length == 0 && key.Equals("name", StringComparison.OrdinalIgnoreCase)) name = value;
                else if (dir.Length == 0 && key.Equals("installdir", StringComparison.OrdinalIgnoreCase)) dir = value;
            }
            if (dir.Equals(installDir, StringComparison.OrdinalIgnoreCase) && appId.All(char.IsAsciiDigit) && appId.Length > 0)
                return (appId, name);
        }
        return null;
    }

    /// <summary>A picture Steam keeps for the app (library_hero, header ...), in either cache layout; "" when there is none.</summary>
    private static string Art(string root, string appId, string kind)
    {
        var cache = Path.Combine(root, "appcache", "librarycache");
        foreach (var candidate in new[]
                 {
                     Path.Combine(cache, appId, kind + ".jpg"), Path.Combine(cache, appId, kind + ".png"),
                     Path.Combine(cache, $"{appId}_{kind}.jpg"), Path.Combine(cache, $"{appId}_{kind}.png"),
                 })
            if (File.Exists(candidate)) return candidate;
        // Newer Steam keeps each picture in a folder named by its hash: librarycache\<appid>\<hash>\<kind>.jpg.
        try
        {
            var dir = new DirectoryInfo(Path.Combine(cache, appId));
            if (!dir.Exists) return "";
            return dir.EnumerateDirectories()
                .SelectMany(sub => new[] { kind + ".jpg", kind + ".png" }.Select(name => new FileInfo(Path.Combine(sub.FullName, name))))
                .Where(file => file.Exists)
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .FirstOrDefault()?.FullName ?? "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>The "key" "value" pairs of a Steam text file (VDF / ACF), with \\ and \" unescaped; none when it cannot be read.</summary>
    internal static IEnumerable<(string Key, string Value)> Pairs(string file) =>
        ReadSmall(file) is { } text
            ? KeyValue().Matches(text).Select(m => (m.Groups["key"].Value, Regex.Unescape(m.Groups["value"].Value)))
            : [];

    private static string? ReadSmall(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Exists && info.Length <= MaxFileBytes ? File.ReadAllText(file) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}

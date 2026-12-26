// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace AmericasLauncher.Services;

/// <summary>
/// What a game's own files say about it. Empty strings where no source had the value. Logo and Splash are full paths
/// of image files the game's manifest names, and exist when they are set.
/// </summary>
internal sealed record GameInfo(
    string Name, string NameSource, string Publisher, string Version, string StoreId, IReadOnlyList<string> Executables,
    string Logo = "", string Splash = "");

/// <summary>
/// Works out a game's name, and what else its files tell, from the game itself, so the launcher knows no game by
/// name. Each value comes from the first source that has it:
/// <list type="number">
/// <item>MicrosoftGame.Config, the manifest of a Microsoft GDK game (name, publisher, version, store ID, exes);</item>
/// <item>appxmanifest.xml, the Windows package manifest beside it;</item>
/// <item>Steam, for a game in a Steam library: its name, and its library art as the splash (Services/SteamLibrary.cs);</item>
/// <item>the exe's version info (product name, file description, version);</item>
/// <item>the folder the game is in, past folders such as bin or game that say nothing;</item>
/// <item>the exe's own file name.</item>
/// </list>
/// The manifests are looked for beside the exe, in the game folder and one folder up. A name the player types wins
/// over all of them (Models/GameEntry.cs).
/// </summary>
internal static class GameIdentity
{
    public const string FromGameConfig = "MicrosoftGame.Config";
    public const string FromAppxManifest = "appxmanifest.xml";
    public const string FromSteam = "Steam";
    public const string FromVersionInfo = "exe version info";
    public const string FromFolder = "folder name";
    public const string FromExeName = "exe name";

    // A manifest is a few kilobytes; anything far larger is not one.
    private const long MaxManifestBytes = 1 << 20;

    private static readonly HashSet<string> PlainFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "game", "games", "bin", "binaries", "win64", "win32", "x64", "x86", "retail", "release", "shipping",
    };

    /// <param name="steamRoot">Steam's folder; null reads it from the registry.</param>
    public static GameInfo Detect(string exe, string folder = "", string? steamRoot = null)
    {
        var name = ""; var source = ""; var publisher = ""; var version = ""; var storeId = "";
        var logo = ""; var splash = "";
        var executables = new List<string>();
        // Image names in a manifest are relative to its folder. One that is rooted, or not there, is skipped.
        void Art(ref string into, string dir, params string?[] names)
        {
            if (into.Length > 0) return;
            foreach (var file in names)
            {
                if (string.IsNullOrWhiteSpace(file) || Path.IsPathRooted(file)) continue;
                try
                {
                    var path = Path.GetFullPath(Path.Combine(dir, file));
                    if (File.Exists(path)) { into = path; return; }
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
            }
        }
        void Take(string from, string? n, string? p, string? v, string? id, IEnumerable<string>? exes = null)
        {
            if (name.Length == 0 && Usable(n)) { name = n!.Trim(); source = from; }
            if (publisher.Length == 0 && Usable(p)) publisher = p!.Trim();
            if (version.Length == 0 && Usable(v)) version = v!.Trim();
            if (storeId.Length == 0 && Usable(id)) storeId = id!.Trim();
            if (executables.Count == 0 && exes != null) executables.AddRange(exes.Where(Usable).Select(e => e.Trim()));
        }

        var dirs = ManifestFolders(exe, folder);
        if (FindAndRead(dirs, FromGameConfig) is (XElement config, string configDir))
        {
            var visuals = First(config, "ShellVisuals");
            var identity = First(config, "Identity");
            Take(FromGameConfig, Attr(visuals, "DefaultDisplayName"), Attr(visuals, "PublisherDisplayName"),
                Attr(identity, "Version"), Attr(identity, "Name"),
                All(config, "Executable").Select(e => Attr(e, "Name")).OfType<string>());
            Art(ref logo, configDir, Attr(visuals, "Square150x150Logo"), Attr(visuals, "Square480x480Logo"),
                Attr(visuals, "Square44x44Logo"), Attr(visuals, "StoreLogo"));
            Art(ref splash, configDir, Attr(visuals, "SplashScreenImage"));
        }
        if (FindAndRead(dirs, FromAppxManifest) is (XElement package, string packageDir))
        {
            var properties = First(package, "Properties");
            var identity = First(package, "Identity");
            var visuals = First(package, "VisualElements");
            var displayName = Text(properties, "DisplayName") ?? Attr(visuals, "DisplayName");
            Take(FromAppxManifest, displayName, Text(properties, "PublisherDisplayName"),
                Attr(identity, "Version"), Attr(identity, "Name"),
                All(package, "Application").Select(e => Attr(e, "Executable")).OfType<string>());
            Art(ref logo, packageDir, Attr(visuals, "Square150x150Logo"), Attr(visuals, "Square44x44Logo"), Text(properties, "Logo"));
            Art(ref splash, packageDir, Attr(First(package, "SplashScreen"), "Image"), Attr(First(package, "DefaultTile"), "Wide310x150Logo"));
        }
        if (SteamLibrary.Find(exe, steamRoot) is { } steam)
        {
            Take(FromSteam, steam.Name, null, null, null);
            // Full paths of pictures Steam keeps, already found on disk (not names relative to a manifest).
            if (splash.Length == 0) splash = steam.Hero.Length > 0 ? steam.Hero : steam.Header;
        }
        if (File.Exists(exe))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(exe);
                Take(FromVersionInfo, Usable(info.ProductName) ? info.ProductName : info.FileDescription,
                    info.CompanyName, Usable(info.ProductVersion) ? info.ProductVersion : info.FileVersion, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        Take(FromFolder, TellingFolder(exe, folder), null, null, null);
        Take(FromExeName, Path.GetFileNameWithoutExtension(exe), null, null, null);
        return new GameInfo(name, source, publisher, version, storeId, executables, logo, splash);
    }

    // "ms-resource:..." points into a resource table the launcher cannot read: not a name.
    private static bool Usable(string? value) =>
        !string.IsNullOrWhiteSpace(value) && !value.TrimStart().StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase);

    private static List<string> ManifestFolders(string exe, string folder)
    {
        var dirs = new List<string>();
        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try { dir = Path.GetFullPath(dir); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return; }
            if (!dirs.Contains(dir, StringComparer.OrdinalIgnoreCase)) dirs.Add(dir);
        }
        var exeDir = string.IsNullOrWhiteSpace(exe) ? null : Path.GetDirectoryName(exe);
        Add(exeDir);
        Add(folder);
        Add(exeDir == null ? null : Path.GetDirectoryName(exeDir));
        return dirs;
    }

    /// <summary>The first readable manifest of that name, and the folder it is in.</summary>
    private static (XElement Root, string Dir)? FindAndRead(IEnumerable<string> dirs, string fileName)
    {
        foreach (var dir in dirs)
        {
            var path = Path.Combine(dir, fileName);
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length > MaxManifestBytes) continue;
                // No DTDs and no outside references: the file is only read for its values.
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
                using var reader = XmlReader.Create(path, settings);
                if (XDocument.Load(reader).Root is { } root) return (root, dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException) { }
        }
        return null;
    }

    // Manifests put their elements in XML namespaces that change between versions: match the local name only.
    private static XElement? First(XElement? root, string name) =>
        root?.DescendantsAndSelf().FirstOrDefault(e => e.Name.LocalName == name);

    private static IEnumerable<XElement> All(XElement root, string name) =>
        root.Descendants().Where(e => e.Name.LocalName == name);

    private static string? Attr(XElement? element, string name) =>
        element?.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;

    private static string? Text(XElement? parent, string name) =>
        parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;

    private static string? TellingFolder(string exe, string folder)
    {
        var start = !string.IsNullOrWhiteSpace(exe) ? Path.GetDirectoryName(exe) : folder;
        for (var dir = start; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
        {
            var leaf = Path.GetFileName(dir.TrimEnd('\\', '/'));
            if (leaf.Length == 0) return null;   // a drive root
            if (!PlainFolders.Contains(leaf)) return leaf;
        }
        return null;
    }
}

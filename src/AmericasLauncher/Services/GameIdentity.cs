// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace AmericasLauncher.Services;

/// <summary>What a game's own files say about it. Empty strings where no source had the value.</summary>
internal sealed record GameInfo(
    string Name, string NameSource, string Publisher, string Version, string StoreId, IReadOnlyList<string> Executables);

/// <summary>
/// Works out a game's name, and what else its files tell, from the game itself, so the launcher knows no game by
/// name. Each value comes from the first source that has it:
/// <list type="number">
/// <item>MicrosoftGame.Config, the manifest of a Microsoft GDK game (name, publisher, version, store ID, exes);</item>
/// <item>appxmanifest.xml, the Windows package manifest beside it;</item>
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
    public const string FromVersionInfo = "exe version info";
    public const string FromFolder = "folder name";
    public const string FromExeName = "exe name";

    // A manifest is a few kilobytes; anything far larger is not one.
    private const long MaxManifestBytes = 1 << 20;

    private static readonly HashSet<string> PlainFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "game", "games", "bin", "binaries", "win64", "win32", "x64", "x86", "retail", "release", "shipping",
    };

    public static GameInfo Detect(string exe, string folder = "")
    {
        var name = ""; var source = ""; var publisher = ""; var version = ""; var storeId = "";
        var executables = new List<string>();
        void Take(string from, string? n, string? p, string? v, string? id, IEnumerable<string>? exes = null)
        {
            if (name.Length == 0 && Usable(n)) { name = n!.Trim(); source = from; }
            if (publisher.Length == 0 && Usable(p)) publisher = p!.Trim();
            if (version.Length == 0 && Usable(v)) version = v!.Trim();
            if (storeId.Length == 0 && Usable(id)) storeId = id!.Trim();
            if (executables.Count == 0 && exes != null) executables.AddRange(exes.Where(Usable).Select(e => e.Trim()));
        }

        var dirs = ManifestFolders(exe, folder);
        if (FindAndRead(dirs, FromGameConfig) is { } config)
        {
            var visuals = First(config, "ShellVisuals");
            var identity = First(config, "Identity");
            Take(FromGameConfig, Attr(visuals, "DefaultDisplayName"), Attr(visuals, "PublisherDisplayName"),
                Attr(identity, "Version"), Attr(identity, "Name"),
                All(config, "Executable").Select(e => Attr(e, "Name")).OfType<string>());
        }
        if (FindAndRead(dirs, FromAppxManifest) is { } package)
        {
            var properties = First(package, "Properties");
            var identity = First(package, "Identity");
            var displayName = Text(properties, "DisplayName") ?? Attr(First(package, "VisualElements"), "DisplayName");
            Take(FromAppxManifest, displayName, Text(properties, "PublisherDisplayName"),
                Attr(identity, "Version"), Attr(identity, "Name"),
                All(package, "Application").Select(e => Attr(e, "Executable")).OfType<string>());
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
        return new GameInfo(name, source, publisher, version, storeId, executables);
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

    private static XElement? FindAndRead(IEnumerable<string> dirs, string fileName)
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
                return XDocument.Load(reader).Root;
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

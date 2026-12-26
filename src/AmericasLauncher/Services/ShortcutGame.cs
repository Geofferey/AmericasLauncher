// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text.RegularExpressions;

namespace AmericasLauncher.Services;

/// <summary>
/// The game behind a shortcut. Some shortcuts start a program that is not the game: a launcher of the game's own
/// (Launcher.exe) or a tool that wraps it (RunAsDate.exe). The shortcut still tells which exe the game is:
/// <list type="bullet">
/// <item>its icon is taken from the game's exe ("…\RDR2.exe,0");</item>
/// <item>its arguments name the game's exe ("… \"…\GTAIV.exe\"").</item>
/// </list>
/// An exe counts only when it exists, is not the target, and sits in the target's folder or the shortcut's Start in
/// folder (or below), so a system icon such as shell32.dll is never taken for the game.
/// </summary>
internal static partial class ShortcutGame
{
    [GeneratedRegex("\"(?<path>[^\"]+?\\.exe)\"|(?<path>[^\\s\"]+?\\.exe)(?=\\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ExeInArguments();

    /// <summary>
    /// The game's own exe when the shortcut starts something else through it, or null when the target is the game.
    /// The icon's exe is taken first, then the first exe the arguments name.
    /// </summary>
    public static string? RealGame(ShortcutService.LinkInfo link)
    {
        if (!GamePaths.GameExeExists(link.Target)) return null;
        var roots = new[] { Path.GetDirectoryName(link.Target), link.WorkingDir }
            .Where(dir => !string.IsNullOrWhiteSpace(dir) && Path.IsPathFullyQualified(dir)).ToList();

        bool IsGame(string? exe)
        {
            if (!GamePaths.GameExeExists(exe) || string.Equals(Path.GetFullPath(exe!), Path.GetFullPath(link.Target), StringComparison.OrdinalIgnoreCase))
                return false;
            return roots.Any(root => GamePaths.InsideGameFolder(root!, Path.GetFullPath(exe!)));
        }

        if (IsGame(link.IconPath)) return Path.GetFullPath(link.IconPath);
        foreach (Match match in ExeInArguments().Matches(link.Arguments))
        {
            var named = match.Groups["path"].Value;
            if (!Path.IsPathFullyQualified(named) && roots.FirstOrDefault() is { } dir) named = Path.Combine(dir, named);
            if (IsGame(named)) return Path.GetFullPath(named);
        }
        return null;
    }
}

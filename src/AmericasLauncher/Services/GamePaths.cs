// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Reflection.PortableExecutable;

namespace AmericasLauncher.Services;

internal static class GamePaths
{
    internal const string ChooseGameExe = "In Settings, select the game's .exe file inside the Game Folder.";
    internal const string NotThe64BitGame = "That .exe is a 32-bit program, not the game. In Settings, select game_scarlett_master.exe inside the Game Folder.";

    internal static bool GameExeExists(string? exe) =>
        !string.IsNullOrWhiteSpace(exe) && Path.IsPathFullyQualified(exe)
        && Path.GetExtension(exe).Equals(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(exe);

    // Compare the validated configuration snapshot with the current setting after launch preparation.
    internal static bool SameExecutableSelection(string configuredExe, string? currentExe) =>
        string.Equals(configuredExe, currentExe, StringComparison.OrdinalIgnoreCase);

    // Players have picked the launcher or a runner as the game; the runner then only says it has no function table.
    private static readonly string[] NotTheGame =
        { "AmericasLauncher.exe", "vodka.exe", "vodka-launcher.exe", "darner.exe", "victory.exe", "larp.exe", "MiniXS.exe", "foxhound.exe" };

    /// <summary>The exe is the launcher or a runner: a player picked it as the game.</summary>
    internal static bool IsLauncherOrRunner(string exe) =>
        NotTheGame.Contains(Path.GetFileName(exe), StringComparer.OrdinalIgnoreCase);

    internal const string RunnerAsGame =
        "Game Exe is the launcher or a runner, not the game. In Settings, select the game's own .exe (usually game_scarlett_master.exe).";

    // The game is a 64-bit image and the runners load nothing else (Vodka: "expected PE32+, found Pe32"), so a
    // 32-bit installer or tool is the wrong file. Only a header that clearly says so is refused.
    internal static bool Is32BitProgram(string exe)
    {
        try
        {
            using var file = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var pe = new PEReader(file);   // reads the headers only, however large the game is
            return pe.PEHeaders.PEHeader is { Magic: PEMagic.PE32 };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            return false;
        }
    }

    // Compare complete path segments. A sibling such as "Game backup" is not inside "Game".
    internal static bool InsideGameFolder(string folder, string exe)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder)) return false;
        var relative = Path.GetRelativePath(folder, exe);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether a game is set and its files are there. It does not judge which game or which architecture: a runner that
    /// needs a specific game (the GTA-style runners need the 64-bit Scarlett exe) says so itself. The game comes from
    /// the Launch Games entry the player paired with the runner, not a shared setting.
    /// </summary>
    internal static string? Problem(string folder, string exe)
    {
        if (string.IsNullOrWhiteSpace(folder) && string.IsNullOrWhiteSpace(exe))
            return "No game is set. Add a game on Launch Games and choose the runner that plays it.";
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
            return "The game's folder is not there any more. Add the game again on Launch Games.";
        if (!GameExeExists(exe) || !InsideGameFolder(folder, exe))
            return "The game's .exe is not there any more. Add the game again on Launch Games.";
        return null;
    }
}

// SPDX-License-Identifier: GPL-2.0-only
using AmericasLauncher.Models;

namespace AmericasLauncher.Services;

/// <summary>The games the player added (AppConfig.Games).</summary>
internal static class GameList
{
    /// <summary>
    /// Settings from before the game list had one game: its folder and exe. That game becomes the first entry, named
    /// from its own files, with no runner yet: the player picks one (or changes it) later. Runs at startup until the
    /// list has a game, and changes nothing once it does. True when the settings changed and need saving.
    /// </summary>
    internal static bool AddConfiguredGame(AppConfig config, Func<string, string, GameInfo>? detect = null)
    {
        if (config.Games.Count > 0 || string.IsNullOrWhiteSpace(config.GameExe)) return false;
        var info = (detect ?? ((exe, folder) => GameIdentity.Detect(exe, folder)))(config.GameExe, config.GameFolder);
        config.Games.Add(new GameEntry
        {
            Id = GameEntry.NewId(),
            Name = info.Name,
            Folder = config.GameFolder,
            Exe = config.GameExe,
        });
        return true;
    }
}

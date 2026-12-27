// SPDX-License-Identifier: GPL-2.0-only
using AmericasLauncher.Models;

namespace AmericasLauncher.Services;

/// <summary>The games the player added (AppConfig.Games).</summary>
internal static class GameList
{
    /// <summary>
    /// The game chosen in the settings (its folder and exe) becomes the first entry, named from its own files. Runs when
    /// the welcome setup ends, with the runner chosen there, and at startup for settings from before the game list, with
    /// no runner yet. Changes nothing once the list has a game. True when the settings changed and need saving.
    /// </summary>
    internal static bool AddConfiguredGame(AppConfig config, string runnerId = "", Func<string, string, GameInfo>? detect = null)
    {
        // The launcher was closed during the welcome setup: it is shown again, and adds the game with its runner.
        if (config.WelcomeSetupDone == false) return false;
        if (config.Games.Count > 0 || string.IsNullOrWhiteSpace(config.GameExe)) return false;
        var info = (detect ?? ((exe, folder) => GameIdentity.Detect(exe, folder)))(config.GameExe, config.GameFolder);
        config.Games.Add(new GameEntry
        {
            Id = GameEntry.NewId(),
            Name = info.Name,
            Folder = config.GameFolder,
            Exe = config.GameExe,
            RunnerId = runnerId,
        });
        return true;
    }
}

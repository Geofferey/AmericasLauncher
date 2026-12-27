// SPDX-License-Identifier: GPL-2.0-only
namespace AmericasLauncher.Models;

/// <summary>
/// One game the player added: its files and the runner that plays it. The same game files can be listed more than
/// once, each copy with its own runner. The name comes from the game's own files (Services/GameIdentity.cs) unless
/// the player gave one.
/// </summary>
public sealed class GameEntry
{
    /// <summary>Stays the same when the game is renamed or its runner changes.</summary>
    public string Id { get; set; } = "";

    /// <summary>The name the launcher shows.</summary>
    public string Name { get; set; } = "";

    /// <summary>The player typed the name: detection never replaces it.</summary>
    public bool NameSetByPlayer { get; set; }

    public string Folder { get; set; } = "";
    public string Exe { get; set; } = "";

    /// <summary>
    /// The runner that plays this entry; "" until the player picks one, <see cref="DirectRunnerId"/> for a game that
    /// starts by itself. It can be changed at any time.
    /// </summary>
    public string RunnerId { get; set; } = "";

    /// <summary>A game started directly: its own exe, with <see cref="Arguments"/>, no runner.</summary>
    public const string DirectRunnerId = "direct";

    /// <summary>A game started directly, through ChronoFelon, so it sees <see cref="RunAsDate"/> instead of today.</summary>
    public const string ChronoFelonRunnerId = RunnerIds.ChronoFelon;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsDirect => RunnerId == DirectRunnerId;

    /// <summary>ChronoFelon: the date the game sees, local time (YYYY-MM-DDTHH:MM:SS). "" until set.</summary>
    public string RunAsDate { get; set; } = "";

    /// <summary>ChronoFelon: keep the clock at <see cref="RunAsDate"/> (true) or let it run on from there (false).</summary>
    public bool RunAsDateFixed { get; set; }

    /// <summary>
    /// ChronoFelon: the date is counted from the moment the game starts instead of being <see cref="RunAsDate"/>:
    /// <see cref="RunAsDateOffset"/> (negative = before now) of <see cref="RunAsDateUnit"/>.
    /// </summary>
    public bool RunAsDateRelative { get; set; }
    public int RunAsDateOffset { get; set; } = -1;

    /// <summary>One of ChronoFelonService.Units.</summary>
    public string RunAsDateUnit { get; set; } = "years";

    /// <summary>ChronoFelon: the game sees the real date again after this many seconds (0 = never).</summary>
    public int RunAsDateReturnAfter { get; set; }

    /// <summary>ChronoFelon: the date is set once the game's window is up, instead of before the game runs.</summary>
    public bool RunAsDateLate { get; set; }

    /// <summary>ChronoFelon: the game starts as administrator. Windows asks each time.</summary>
    public bool RunAsAdmin { get; set; }

    /// <summary>Gives this game the ChronoFelon settings of another.</summary>
    public void CopyDateSettings(GameEntry from)
    {
        (RunAsDate, RunAsDateFixed) = (from.RunAsDate, from.RunAsDateFixed);
        (RunAsDateRelative, RunAsDateOffset, RunAsDateUnit) = (from.RunAsDateRelative, from.RunAsDateOffset, from.RunAsDateUnit);
        (RunAsDateReturnAfter, RunAsDateLate, RunAsAdmin) = (from.RunAsDateReturnAfter, from.RunAsDateLate, from.RunAsAdmin);
    }

    /// <summary>The command line a directly started game gets ("" = none).</summary>
    public string Arguments { get; set; } = "";

    /// <summary>
    /// For a game started directly: a program that starts it, such as a launcher of its own next to it ("" = the game's
    /// own exe starts). <see cref="Exe"/> stays the game's own exe: its name and art, and the process that is followed.
    /// </summary>
    public string LauncherExe { get; set; } = "";

    /// <summary>The folder a directly started game starts in ("" = the exe's own folder), as a shortcut's Start in.</summary>
    public string WorkingFolder { get; set; } = "";

    /// <summary>
    /// The icon the game shows, as a shortcut gives it: a file (.ico, .exe or .dll) and the icon's index in it. "" uses
    /// the game's own art (its manifest's logo, else its exe's icon). Some games start through an exe of their own whose
    /// icon is not the game's.
    /// </summary>
    public string IconPath { get; set; } = "";
    public int IconIndex { get; set; }

    public static string NewId() => Guid.NewGuid().ToString("N");
}

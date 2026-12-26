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

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsDirect => RunnerId == DirectRunnerId;

    /// <summary>The command line a directly started game gets ("" = none).</summary>
    public string Arguments { get; set; } = "";

    public static string NewId() => Guid.NewGuid().ToString("N");
}

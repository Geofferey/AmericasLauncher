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

    /// <summary>The runner that plays this entry; "" until the player picks one. It can be changed at any time.</summary>
    public string RunnerId { get; set; } = "";

    public static string NewId() => Guid.NewGuid().ToString("N");
}

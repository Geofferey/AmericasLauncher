// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text.Json;

namespace AmericasLauncher.Services;

internal static class ProfileSaveReplacement
{
    private sealed record Pending(string Ready, string Aside, string OriginalHash, string ReplacementHash);
    private static string Journal(string saves) => saves + ".replacement.json";

    // A pending record only makes a missing target eligible for guarded recovery.
    // It does not authorize a replacement until Recover verifies the original.
    internal static bool CanOffer(string saves) => Directory.Exists(saves)
        || !Path.Exists(saves) && File.Exists(Journal(saves));

    internal static void Replace(string ready, string saves)
    {
        FolderTransfer.CheckPath(ready);
        FolderTransfer.CheckPath(saves);
        Recover(saves);
        if (!Directory.Exists(ready) || !Directory.Exists(saves)
            || !string.Equals(Path.GetDirectoryName(ready), Path.GetDirectoryName(saves), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Cannot verify the named profile replacement folders.");
        FolderTransfer.Measure(ready);
        FolderTransfer.Measure(saves);
        string suffix = ".replaced." + Guid.NewGuid().ToString("N");
        string journal = Journal(saves);
        string staging = journal + suffix + ".tmp";
        try
        {
            using (var file = new FileStream(staging, FileMode.CreateNew))
            {
                JsonSerializer.Serialize(file, new Pending(Path.GetFileName(ready), Path.GetFileName(saves + suffix),
                    SaveScanner.ContentHash(saves), SaveScanner.ContentHash(ready)));
                file.Flush(flushToDisk: true);
            }
            File.Move(staging, journal);
            FolderSwap.Replace(ready, saves, suffix, keepAside: true);
            File.Delete(journal);
        }
        finally
        {
            try { File.Delete(staging); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static void Recover(string saves)
    {
        FolderTransfer.CheckPath(saves);
        var journal = Journal(saves);
        FolderTransfer.CheckPath(journal);
        Pending? pending;
        try
        {
            using var file = File.OpenRead(journal);
            pending = JsonSerializer.Deserialize<Pending>(file);
        }
        catch (FileNotFoundException) when (!Path.Exists(journal)) { return; }
        catch (JsonException error) { throw new IOException("Cannot verify the interrupted save replacement. Keep all recovery folders.", error); }

        string prefix = Path.GetFileName(saves) + ".replaced.";
        if (pending == null || string.IsNullOrEmpty(pending.Ready) || string.IsNullOrEmpty(pending.Aside)
            || pending.Ready != Path.GetFileName(pending.Ready) || pending.Ready is "." or ".."
            || pending.Ready.Contains(':') || !pending.Aside.StartsWith(prefix, StringComparison.Ordinal)
            || !Guid.TryParseExact(pending.Aside[prefix.Length..], "N", out _))
            throw new IOException("Cannot verify the interrupted save replacement. Keep all recovery folders.");

        var parent = Path.GetDirectoryName(saves)!;
        var ready = Path.Combine(parent, pending.Ready);
        var aside = Path.Combine(parent, pending.Aside);
        FolderTransfer.CheckPath(ready);
        FolderTransfer.CheckPath(aside);

        static bool Matches(string folder, string hash)
        {
            if (!Directory.Exists(folder)) return false;
            FolderTransfer.Measure(folder);
            return SaveScanner.ContentHash(folder) == hash;
        }

        if (!Path.Exists(saves) && Matches(aside, pending.OriginalHash))
            Directory.Move(aside, saves);
        else if (Path.Exists(aside)
            ? Path.Exists(ready) || !Matches(aside, pending.OriginalHash) || !Matches(saves, pending.ReplacementHash)
            : !Matches(saves, pending.OriginalHash))
            throw new IOException("The profile has conflicting save recovery folders. Keep all copies.");
        File.Delete(journal);
    }
}

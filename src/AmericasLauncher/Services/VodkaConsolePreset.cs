// SPDX-License-Identifier: GPL-2.0-only
using System.IO;

namespace AmericasLauncher.Services;

internal static class VodkaConsolePreset
{
    // The caller holds the save lease. Vodka can rewrite settings.ini, so keep
    // the list of keys changed by the preset beside it rather than in a comment.
    internal static void Apply(string path, (string Key, string Value)[] preset, string mode, bool legacyReset = false)
    {
        bool on = mode == "pro";
        var marker = path + ".al-ps5-pro";
        FolderTransfer.CheckPath(marker);
        HashSet<string> tracked;
        try { tracked = File.ReadAllLines(marker).ToHashSet(StringComparer.Ordinal); }
        catch (FileNotFoundException) { tracked = new(StringComparer.Ordinal); }
        catch (DirectoryNotFoundException) when (!on && !legacyReset) { return; }
        if (tracked.Any(key => !preset.Any(setting => setting.Key == key)))
            throw new IOException("Cannot read the PS5 Pro settings record.");
        if (!on && tracked.Count == 0 && !legacyReset) return;

        void Confirm()
        {
            FolderTransfer.CheckPath(marker);
            if (!VodkaDefaultSaves.CanWrite(path, directory: false))
                throw new IOException("PS5 Pro requires an existing safe Vodka settings.ini. Start this profile in Series S or Series X first.");
        }

        // S/X can let the runner regenerate a missing file. Keep the record
        // in case the regenerated settings still contain any tracked values.
        if (!on && !legacyReset)
        {
            FolderTransfer.CheckPath(path);
            try { File.GetAttributes(path); }
            catch (FileNotFoundException) { return; }
        }
        Confirm();
        CnfIni.Update(path, text =>
        {
            var values = CnfIni.Rows(text).GroupBy(row => row.Key).ToDictionary(rows => rows.Key, rows => rows.Last().Value);
            var changes = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var (key, value) in preset)
            {
                var current = values.GetValueOrDefault(key);
                if (on && current != value) changes.Add(key, value);
                if (!on && current == value && (legacyReset || tracked.Contains(key))) changes.Add(key, "default");
            }
            if (changes.Count == 0) return text;
            if (on && changes.Keys.Any(key => !tracked.Contains(key)))
            {
                // Publish ownership before changing settings, so an interruption
                // cannot leave applied values with no record for later cleanup.
                Confirm();
                tracked.UnionWith(changes.Keys);
                var temp = marker + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        using var writer = new StreamWriter(stream, leaveOpen: true);
                        foreach (var key in tracked) writer.WriteLine(key);
                        writer.Flush();
                        stream.Flush(flushToDisk: true);
                    }
                    File.Move(temp, marker, overwrite: true);
                }
                finally { File.Delete(temp); }
            }
            return CnfIni.ReplaceFlatValues(text, changes);
        }, Confirm);
        if (!on)
        {
            FolderTransfer.CheckPath(marker);
            File.Delete(marker);
        }
    }
}

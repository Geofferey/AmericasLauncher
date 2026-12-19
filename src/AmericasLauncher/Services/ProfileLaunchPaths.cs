// SPDX-License-Identifier: GPL-2.0-only
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;

namespace AmericasLauncher.Services;

internal static class ProfileLaunchPaths
{
    internal static bool Verify(IDictionary<string, string?> environment, string workDir, string catalog,
        string? namedRoot = null, Guid? writer = null)
    {
        // A client that has never enabled profiles has no reserved namespace.
        try { File.GetAttributes(catalog); }
        catch (Exception error) when (namedRoot == null && error is FileNotFoundException or DirectoryNotFoundException) { return false; }
        FolderTransfer.CheckPath(catalog);
        string reserved = Identity(catalog);
        string? canonicalNamed = namedRoot == null ? null : Identity(namedRoot);
        string? canonicalBindings = null;
        if (namedRoot != null)
        {
            FolderTransfer.CheckPath(namedRoot);
            if (!Directory.Exists(namedRoot) || canonicalNamed == null || !Under(canonicalNamed, reserved)
                || SharedSaves.NamedProfileHome(catalog, namedRoot) is not { } home
                || !string.Equals(Path.Combine(home, "data"), namedRoot, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Cannot verify ownership of the named save profile.");
            var marker = Path.Combine(home, "writer.json");
            FolderTransfer.CheckPath(marker);
            if (!new ProfileWriterSession(marker).IsOwnedBy(writer))
                throw new IOException("Cannot verify ownership of the named save profile.");
            var bindings = Path.Combine(namedRoot, "bindings.ini");
            FolderTransfer.CheckPath(bindings);
            canonicalBindings = Identity(bindings);
        }

        void Check(string path, string? owned = null, bool cache = false)
        {
            string destination = Identity(Path.GetFullPath(path, workDir));
            if ((Under(destination, reserved) || cache && Under(reserved, destination))
                && !string.Equals(owned, destination, StringComparison.OrdinalIgnoreCase))
                throw new IOException("This launch path overlaps launcher-owned save profiles. Select the profile in the launcher.");
        }

        foreach (var key in new[] { "LARP_DATA_DIR", "KOVAK_DATA_DIR", "VICTORY_DATA_DIR", "DARNER_DATA_DIR", "VICTORY_HOME", "DARNER_HOME",
            "LARP_CACHE_DIR", "KOVAK_CACHE_DIR", "VICTORY_CACHE_DIR", "LARP_MNK_BINDINGS" })
            if (environment.TryGetValue(key, out var path) && !string.IsNullOrWhiteSpace(path))
                Check(path, key switch { "LARP_DATA_DIR" => canonicalNamed, "LARP_MNK_BINDINGS" => canonicalBindings, _ => null },
                    cache: key.EndsWith("_CACHE_DIR", StringComparison.Ordinal));

        foreach (var (key, folder) in new[] { ("LARP_DATA_DIR", "data"), ("LARP_CACHE_DIR", "cache") })
        {
            if (environment.TryGetValue(key, out var configured) && !string.IsNullOrEmpty(configured)) continue;
            bool cache = folder == "cache";
            Check(Path.Combine(workDir, folder), cache: cache);
            environment.TryGetValue("LOCALAPPDATA", out var local);
            if (string.IsNullOrWhiteSpace(local))
                local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(local)) Check(Path.Combine(local, "larp", folder), cache: cache);
        }
        return true;
    }

    private static bool Under(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    // Open the closest existing ancestor, so linked and short paths are checked even
    // when the runner would create the final directory itself.
    private static string Identity(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var missing = new Stack<string>();
        while (true)
        {
            using var directory = PInvoke.CreateFile(path, 0, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE
                | FILE_SHARE_MODE.FILE_SHARE_DELETE, null, FILE_CREATION_DISPOSITION.OPEN_EXISTING,
                FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS, null);
            if (!directory.IsInvalid)
            {
                var result = new StringBuilder(32768);
                const uint volumeNameGuid = 1;
                uint length = GetFinalPathNameByHandle(directory, result, (uint)result.Capacity, volumeNameGuid);
                if (length == 0 || length >= result.Capacity)
                    throw new IOException("Cannot verify the launch storage path: " + path, new Win32Exception());
                return Path.TrimEndingDirectorySeparator(Path.Combine(result.ToString(), Path.Combine(missing.ToArray())));
            }

            int error = Marshal.GetLastPInvokeError();
            string? parent = Path.GetDirectoryName(path);
            if (error is not (2 or 3) || parent == null)
                throw new IOException("Cannot verify the launch storage path: " + path, new Win32Exception(error));
            missing.Push(Path.GetFileName(path));
            path = parent;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint count, uint flags);
}

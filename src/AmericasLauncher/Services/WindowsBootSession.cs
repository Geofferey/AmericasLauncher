// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics.Eventing.Reader;

namespace AmericasLauncher.Services;

internal static class WindowsBootSession
{
    // The ordered System records identify the kernel start without requiring a
    // new boot environment GUID or relying on a wall-clock time. A hybrid boot
    // can be recorded for a writer, but cannot clear a pending session.
    internal static ProfileWriterSession.Boot? Read()
    {
        try
        {
            var query = new EventLogQuery("System", PathType.LogName,
                "*[System[(Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27) or "
                + "(Provider[@Name='Microsoft-Windows-Kernel-General'] and EventID=12)]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            using var boot = reader.ReadEvent();
            if (boot?.Id != 27 || boot.RecordId is not > 0
                || boot.Properties.Count == 0 || boot.Properties[0].Value is not uint type)
                return null;
            if (type != 0) return new(0, -boot.RecordId.Value);
            using var start = reader.ReadEvent();
            if (start?.Id != 12 || boot.MachineName != start.MachineName
                || start.RecordId is not > 0 || start.RecordId >= boot.RecordId)
                return null;
            return new(start.RecordId.Value, boot.RecordId.Value);
        }
        catch (Exception error) when (error is EventLogException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

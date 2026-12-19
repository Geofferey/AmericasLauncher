// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text.Json;

namespace AmericasLauncher.Services;

// The Shared Saves lease must cover each call and any subsequent write or launch.
internal sealed class ProfileWriterSession(string path)
{
    internal const string Blocked = "A previous game may still be writing to this profile. Use Restart in Windows, then try again.";
    internal sealed record Boot(long KernelStartRecord, long ColdBootRecord)
    {
        internal bool Verified => ColdBootRecord switch
        {
            0 or long.MinValue => false,
            < 0 => true,
            _ => KernelStartRecord > 0 && ColdBootRecord > KernelStartRecord
        };
    }
    // WriterHoldsLease: the writer was started with its own copy of the Shared Saves lease (GuardedGameJob) and
    // holds it until its last process exits. Records without it keep the job query and the restart rule.
    private sealed record Pending(Guid Job, Boot Boot, bool WriterHoldsLease = false);

    internal bool IsOwnedBy(Guid? job)
    {
        if (job is not { } id || id == Guid.Empty) return false;
        try
        {
            using var file = File.OpenRead(path);
            return JsonSerializer.Deserialize<Pending>(file)?.Job == id;
        }
        catch (JsonException error) { throw new IOException(Blocked, error); }
    }

    internal Guid Begin(Boot boot, bool writerHoldsLease = false)
    {
        if (!boot.Verified)
            throw new IOException("Cannot verify the Windows boot session.");
        Guid job = Guid.NewGuid();
        string staging = path + "." + job.ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(staging, FileMode.CreateNew))
            {
                JsonSerializer.Serialize(file, new Pending(job, boot, writerHoldsLease));
                file.Flush(flushToDisk: true);
            }
            File.Move(staging, path);
            return job;
        }
        finally
        {
            try { File.Delete(staging); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    internal void Recover(Boot? boot, Func<Guid, bool?> queryEmpty, Action validateAndRecover)
    {
        Pending? pending;
        try
        {
            using var file = File.OpenRead(path);
            pending = JsonSerializer.Deserialize<Pending>(file);
        }
        catch (FileNotFoundException) when (!Path.Exists(path)) { return; }
        catch (JsonException error) { throw new IOException(Blocked, error); }

        if (pending is not { Job: var job, Boot: { } previous } || job == Guid.Empty
            || previous.ColdBootRecord is 0 or long.MinValue)
            throw new IOException(Blocked);

        // Every caller holds the Shared Saves lease. A writer that holds its own copy of it has therefore exited,
        // whether or not its job can still be opened.
        if (!pending.WriterHoldsLease)
        {
            bool? empty = queryEmpty(job);
            bool restarted = boot is { Verified: true, ColdBootRecord: > 0 } current
                && current.KernelStartRecord > Math.Abs(previous.ColdBootRecord);
            if (empty != true && (empty == false || !restarted))
                throw new IOException(Blocked);
        }

        validateAndRecover();
        File.Delete(path);
    }
}

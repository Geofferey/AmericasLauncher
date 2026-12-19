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

    internal Guid Begin(Boot boot)
    {
        if (!boot.Verified)
            throw new IOException("Cannot verify the Windows boot session.");
        var job = Guid.NewGuid();
        Publish(new Pending(job, boot), overwrite: false);
        return job;
    }

    // The wrapper is still suspended and already owns a duplicate of the lease.
    internal void ConfirmLeaseHandover(Guid job)
    {
        var pending = JsonSerializer.Deserialize<Pending>(File.ReadAllText(path));
        if (pending is not { Boot.Verified: true, WriterHoldsLease: false } || pending.Job != job)
            throw new IOException(Blocked);
        Publish(pending with { WriterHoldsLease = true }, overwrite: true);
    }

    private void Publish(Pending pending, bool overwrite)
    {
        var job = Guid.NewGuid();
        string staging = path + "." + job.ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(staging, FileMode.CreateNew))
            {
                JsonSerializer.Serialize(file, pending);
                file.Flush(flushToDisk: true);
            }
            File.Move(staging, path, overwrite);
        }
        finally
        {
            try { File.Delete(staging); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    internal void Recover(Boot? boot, Func<Guid, bool?> queryEmpty, Action validateAndRecover, bool leaseHeld = false)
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

        bool? empty = queryEmpty(job);
        bool restarted = boot is { Verified: true, ColdBootRecord: > 0 } current
            && current.KernelStartRecord > Math.Abs(previous.ColdBootRecord);
        if (empty != true && (empty == false || !(restarted || leaseHeld && pending.WriterHoldsLease && previous.Verified)))
            throw new IOException(Blocked);

        validateAndRecover();
        File.Delete(path);
    }
}

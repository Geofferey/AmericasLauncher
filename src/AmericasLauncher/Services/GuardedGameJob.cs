// SPDX-License-Identifier: GPL-2.0-only
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.Console;
using Windows.Win32.System.JobObjects;
using Windows.Win32.System.Threading;

namespace AmericasLauncher.Services;

/// <summary>Tracks the guarded command wrapper, Vodka, and any in-game relaunches.</summary>
/// <remarks>
/// With a lease (the Shared Saves play lease), the wrapper this job spawns gets its own inheritable copy of the lease
/// handle before it runs. The copy is the same open lock file, so the lease stays held after the launcher's handle
/// closes (--close-on-start, a crash, Task Manager) for as long as a game process holds it: the wrapper passes it to
/// Vodka, and Vodka passes it to the new process of an in-game relaunch (XLaunchNewGame, which inherits handles).
/// The launcher still holds its original lease until session cleanup.
/// </remarks>
internal sealed class GuardedGameJob(Guid? sessionId = null, SafeHandle? lease = null, Action? confirmHandover = null) : IDisposable
{
    internal Guid? SessionId => sessionId;
    private SafeFileHandle? _job;
    internal StreamWriter? Input { get; private set; }
    private volatile bool _writerMayBeRunning;
    internal bool CanRelease => !_writerMayBeRunning;

    internal unsafe Process Start(ProcessStartInfo start)
    {
        _job = PInvoke.CreateJobObject(null, sessionId is { } id ? Name(id) : null!);
        if (_job.IsInvalid || sessionId != null && Marshal.GetLastPInvokeError() == 183) throw new Win32Exception();

        var inherit = new SECURITY_ATTRIBUTES { nLength = (uint)sizeof(SECURITY_ATTRIBUTES), bInheritHandle = true };
        if (!PInvoke.CreatePipe(out var readPipe, out var writePipe, inherit, 0))
            throw new Win32Exception();
        using (readPipe)
        {
            try
            {
                if (!PInvoke.SetHandleInformation(writePipe, (uint)HANDLE_FLAGS.HANDLE_FLAG_INHERIT, 0))
                    throw new Win32Exception();

                var info = new STARTUPINFOW
                {
                    cb = (uint)sizeof(STARTUPINFOW),
                    dwFlags = STARTUPINFOW_FLAGS.STARTF_USESTDHANDLES,
                    hStdInput = new HANDLE(readPipe.DangerousGetHandle()),
                    hStdOutput = PInvoke.GetStdHandle(STD_HANDLE.STD_OUTPUT_HANDLE),
                    hStdError = PInvoke.GetStdHandle(STD_HANDLE.STD_ERROR_HANDLE)
                };
                var executable = start.FileName.Trim();
                if (!executable.StartsWith('"') || !executable.EndsWith('"')) executable = '"' + executable + '"';
                Span<char> command = (executable + " " + start.Arguments + '\0').ToCharArray();
                var environment = string.Join('\0', start.Environment.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(pair => pair.Key + "=" + pair.Value)) + "\0\0";
                var flags = PROCESS_CREATION_FLAGS.CREATE_SUSPENDED | PROCESS_CREATION_FLAGS.CREATE_UNICODE_ENVIRONMENT;
                if (start.CreateNoWindow) flags |= PROCESS_CREATION_FLAGS.CREATE_NO_WINDOW;

                fixed (char* block = environment)
                {
                    if (!PInvoke.CreateProcess(null!, ref command, null, null, true, flags, block,
                            start.WorkingDirectory, info, out var child))
                        throw new Win32Exception();

                    using var processHandle = new SafeFileHandle(child.hProcess, ownsHandle: true);
                    using var thread = new SafeFileHandle(child.hThread, ownsHandle: true);
                    Process? process = null;
                    try
                    {
                        // The wrapper cannot start a descendant before assignment succeeds.
                        if (!PInvoke.AssignProcessToJobObject(_job, processHandle)) throw new Win32Exception();
                        // Nor before it holds the lease: a failed handover ends the suspended wrapper below.
                        if (lease != null)
                        {
                            HandOver(lease, processHandle);
                            confirmHandover?.Invoke();
                        }
                        process = Process.GetProcessById((int)child.dwProcessId);
                        _ = process.SafeHandle; // Keep the original process identity even after the wrapper exits.
                        Input = new StreamWriter(new FileStream(writePipe, FileAccess.Write), Console.InputEncoding)
                        {
                            AutoFlush = true
                        };
                        if (PInvoke.ResumeThread(thread) == uint.MaxValue) throw new Win32Exception();
                        _writerMayBeRunning = true;
                        return process;
                    }
                    catch (Exception startError)
                    {
                        // A failed start never resumed the wrapper. Report if
                        // Windows also refuses to remove that suspended process.
                        var cleanupError = PInvoke.TerminateProcess(processHandle, 1) ? null : new Win32Exception();
                        process?.Dispose();
                        if (cleanupError != null)
                            throw new IOException("Could not remove the suspended launcher process.", new AggregateException(startError, cleanupError));
                        throw;
                    }
                }
            }
            catch
            {
                writePipe.Dispose();
                throw;
            }
        }
    }

    // The copy's value is only meaningful inside the wrapper, which never uses it: it is held, and inherited, until exit.
    private static unsafe void HandOver(SafeHandle lease, SafeHandle process)
    {
        bool leaseHeld = false, processHeld = false;
        try
        {
            lease.DangerousAddRef(ref leaseHeld);
            process.DangerousAddRef(ref processHeld);
            HANDLE copy;
            if (!PInvoke.DuplicateHandle(PInvoke.GetCurrentProcess(), new HANDLE(lease.DangerousGetHandle()),
                    new HANDLE(process.DangerousGetHandle()), &copy, 0, true, DUPLICATE_HANDLE_OPTIONS.DUPLICATE_SAME_ACCESS))
                throw new Win32Exception();
        }
        finally
        {
            if (leaseHeld) lease.DangerousRelease();
            if (processHeld) process.DangerousRelease();
        }
    }

    private static string Name(Guid id) => @"Global\AmericasLauncher.SaveProfile." + id.ToString("N");

    internal static bool? QueryEmpty(Guid id)
    {
        const uint jobObjectQuery = 4;
        using var job = PInvoke.OpenJobObject(jobObjectQuery, false, Name(id));
        // The last handle can disappear while a writer survives.
        return job.IsInvalid ? null : QueryEmpty(job);
    }

    private bool IsEmpty() => QueryEmpty(_job!) == true;

    private static unsafe bool? QueryEmpty(SafeFileHandle job)
    {
        JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info;
        return PInvoke.QueryInformationJobObject(job, JOBOBJECTINFOCLASS.JobObjectBasicAccountingInformation,
            new Span<byte>(&info, sizeof(JOBOBJECT_BASIC_ACCOUNTING_INFORMATION))) ? info.ActiveProcesses == 0 : null;
    }

    internal async Task WaitForExitAsync()
    {
        // A failed query is not proof of exit. Keep the writer lock while retrying.
        while (!IsEmpty()) await Task.Delay(200).ConfigureAwait(false);
        _writerMayBeRunning = false;
    }

    internal void Stop()
    {
        if (_job != null && !PInvoke.TerminateJobObject(_job, 1) && !IsEmpty())
            throw new Win32Exception();
    }

    public void Dispose()
    {
        try { Input?.Dispose(); }
        catch (IOException) { /* The child closed its pipe. */ }
        finally { _job?.Dispose(); }
    }
}

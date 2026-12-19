// SPDX-License-Identifier: GPL-2.0-only
using System.ComponentModel;
using System.Diagnostics;
using AmericasLauncher.Services;

internal static class GuardedGameChecks
{
    private const int LockUnavailable = 31;

    internal static async Task<int> MutateAsync(string root, string ready, string target, string mode)
    {
        var store = new SharedSaves(root);
        try
        {
            using var mutation = store.BeginPrivateMutation();
            mutation.VerifyTarget(target);
            if (mode == "hold")
            {
                File.WriteAllText(ready + ".held", "");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                while (!File.Exists(ready + ".release")) await Task.Delay(100, timeout.Token);
            }
            else
            {
                // Model the selected-target Install sequence using the production lease.
                var backup = target + ".test-initial";
                mutation.VerifyTarget(backup);
                SaveBackupStore.CopySnapshot(target, backup);
                mutation.Replace(ready, target, ".replaced");
            }
            return 0;
        }
        catch (IOException ex) when (ex.Message.StartsWith("Shared saves are in use.", StringComparison.Ordinal))
        {
            return LockUnavailable;
        }
    }

    internal static async Task RunAsync(SharedSaves store, SharedSaves second, SharedSaves.Runner runner,
        SharedSaves.Runner peer, string fixture)
    {
        Directory.CreateDirectory(fixture);
        var started = Path.Combine(fixture, "started");
        var finish = Path.Combine(fixture, "finish");
        File.WriteAllText(Path.Combine(fixture, "writer.ps1"), """
            Set-Content -LiteralPath started -Value "$env:AL_TEST_WRITER|$($args[0])"
            while (-not (Test-Path -LiteralPath finish)) { Start-Sleep -Milliseconds 100 }
            """);
        File.WriteAllText(Path.Combine(fixture, "wrapper.cmd"), """
            @echo off
            start "" /b "%AL_TEST_SHELL%" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File writer.ps1 "two words"
            """);
        var staged = Path.Combine(fixture, "replacement");
        SaveBackupStore.CopySnapshot(runner.Folder, staged);
        File.WriteAllText(Path.Combine(staged, "mutation-marker"), "new");
        var original = SaveScanner.ContentHash(runner.Folder);
        var replacement = SaveScanner.ContentHash(staged);
        var sharingRoot = Path.GetDirectoryName(store.Folder)!;
        Process SpawnMutation(string mode)
        {
            var program = Environment.ProcessPath!;
            var start = new ProcessStartInfo(program) { WorkingDirectory = fixture, UseShellExecute = false, CreateNoWindow = true };
            if (Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(GuardedGameChecks).Assembly.Location);
            foreach (var arg in new[] { "--private-mutation", sharingRoot, staged, runner.Folder, mode })
                start.ArgumentList.Add(arg);
            return Process.Start(start) ?? throw new InvalidOperationException("Could not start the mutation check.");
        }

        async Task<int> MutationExitAsync(string mode, CancellationToken token)
        {
            using var process = SpawnMutation(mode);
            try { await process.WaitForExitAsync(token); return process.ExitCode; }
            finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        }

        ProcessStartInfo StartInfo(string file) => new(file, "/d /c wrapper.cmd")
        {
            WorkingDirectory = fixture,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            Environment =
            {
                ["AL_TEST_SHELL"] = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                ["AL_TEST_WRITER"] = "synthetic"
            }
        };

        static void MustBeLocked(Action operation)
        {
            try { operation(); }
            catch (IOException ex) when (ex.Message.StartsWith("Shared saves are in use.", StringComparison.Ordinal)) { return; }
            throw new Exception("A second Shared Saves instance was not blocked by the guarded writer lock.");
        }

        async Task PlayAsync(bool stop)
        {
            File.Delete(started);
            File.Delete(finish);
            using var lease = store.BeginVerifiedPlay(runner.Id, runner.Name, runner.Folder);
            using var job = new GuardedGameJob();
            using var wrapper = job.Start(StartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var wait = job.WaitForExitAsync();
            try
            {
                await wrapper.WaitForExitAsync(timeout.Token);
                while (!File.Exists(started)) await Task.Delay(100, timeout.Token);
                if (job.CanRelease || wait.IsCompleted)
                    throw new Exception("The wrapper exited before its synthetic writer, but the job was marked finished.");
                // These operations would change state if the lease were released here.
                if (stop) MustBeLocked(() => second.Move(store.Folder, fixture, [runner, peer]));
                else
                {
                    MustBeLocked(() => second.Enable([runner, peer], null));
                    if (await MutationExitAsync("replace", timeout.Token) != LockUnavailable
                        || SaveScanner.ContentHash(runner.Folder) != original
                        || Directory.Exists(runner.Folder + ".test-initial") || !Directory.Exists(staged))
                        throw new Exception("A separate process changed the private saves or created a backup while the writer was alive.");
                }
                if (File.ReadAllText(started).Trim() != "synthetic|two words")
                    throw new Exception("Guarded startup changed the effective environment, working directory or arguments.");
                if (stop) job.Stop();
                else File.WriteAllText(finish, "");
                await wait.WaitAsync(timeout.Token);
                if (!job.CanRelease) throw new Exception("Confirmed job exit did not allow lease release.");
            }
            finally
            {
                if (!job.CanRelease) job.Stop();
                await wait.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }

        using (store.BeginVerifiedPlay(runner.Id, runner.Name, runner.Folder))
        using (var failed = new GuardedGameJob())
        {
            try
            {
                using var unexpected = failed.Start(StartInfo(Path.Combine(fixture, "missing-shell.exe")));
                throw new Exception("A missing executable started.");
            }
            catch (Win32Exception) when (failed.CanRelease) { }
        }
        await PlayAsync(stop: false);

        using var mutationTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using (var holder = SpawnMutation("hold"))
        {
            try
            {
                while (!File.Exists(staged + ".held")) await Task.Delay(100, mutationTimeout.Token);
                MustBeLocked(() => { using var writer = store.BeginVerifiedPlay(runner.Id, runner.Name, runner.Folder); });
                MustBeLocked(() => { using var mutation = store.BeginPrivateMutation(); });
                File.WriteAllText(staged + ".release", "");
                await holder.WaitForExitAsync(mutationTimeout.Token);
                if (holder.ExitCode != 0) throw new Exception("The competing mutation did not release its lease.");
            }
            finally { if (!holder.HasExited) holder.Kill(entireProcessTree: true); }
        }

        try
        {
            using var mutation = store.BeginPrivateMutation();
            mutation.Replace(Path.Combine(fixture, "missing-stage"), runner.Folder, ".replaced");
            throw new Exception("A missing staged save was accepted.");
        }
        catch (DirectoryNotFoundException) { }
        if (SaveScanner.ContentHash(runner.Folder) != original)
            throw new Exception("Failed replacement changed the original saves.");
        if (await MutationExitAsync("replace", mutationTimeout.Token) != 0
            || SaveScanner.ContentHash(runner.Folder) != replacement
            || SaveScanner.ContentHash(runner.Folder + ".test-initial") != original
            || SaveScanner.ContentHash(runner.Folder + ".replaced") != original)
            throw new Exception("Replacement after writer exit did not preserve both recovery copies.");
        Console.WriteLine("Passed cross-process writer/mutation exclusion, failed replacement, and post-exit replacement");

        second.Enable([runner, peer], null);
        await PlayAsync(stop: true);
        second.Move(store.Folder, fixture, [runner, peer]);
        second.Move(second.DataFolder(second.Read()), null, [runner, peer]);
        second.Disable();
        Console.WriteLine("Passed guarded failed start, wrapper exit, normal writer exit, Stop and cross-instance locking");
    }

    internal static async Task RunNamedRecoveryAsync(string fixture)
    {
        Directory.CreateDirectory(fixture);
        var store = new SharedSaves(Path.Combine(fixture, "shared-saves"));
        var catalog = Path.Combine(fixture, "save-profiles");
        var alex = Path.Combine(catalog, Guid.NewGuid().ToString("N"));
        var blair = Path.Combine(catalog, Guid.NewGuid().ToString("N"));
        var saves = Path.Combine(alex, "data", "7952987A", "saves");
        var other = Path.Combine(blair, "data", "7952987A", "saves");
        Directory.CreateDirectory(saves);
        Directory.CreateDirectory(other);
        var settings = Path.Combine(Path.GetDirectoryName(saves)!, "settings.ini");
        var otherSettings = Path.Combine(Path.GetDirectoryName(other)!, "settings.ini");
        const string initialSettings = "[picture]\n; Values: default, medium, high\ntexture_quality = medium\n";
        File.WriteAllText(settings, initialSettings);
        var defaultSettings = Path.Combine(fixture, "default-settings.ini");
        File.WriteAllText(defaultSettings, initialSettings);
        (string Key, string Value)[] preset = [("texture_quality", "high"), ("lighting_quality", "high")];

        static string? Texture(string path) => CnfIni.Rows(File.ReadAllText(path)).Single(row => row.Key == "texture_quality").Value;

        void Annotated(string path, Func<bool> confirmed) => store.ApplyNamedSettings(path, confirmed,
            () => CnfIni.Save(path, "picture", "texture_quality", "high", "medium"));

        // The launch preparation owns the save lease. A fresh named profile
        // must first let Vodka create a genuine settings file in S or X mode.
        using (store.BeginPrivateMutation())
        {
            Reject(() => VodkaConsolePreset.Apply(otherSettings, preset, "pro"));
            VodkaConsolePreset.Apply(otherSettings, preset, "s");
            VodkaConsolePreset.Apply(otherSettings, preset, "x");
            if (File.Exists(otherSettings) || File.Exists(otherSettings + ".al-ps5-pro"))
                throw new Exception("The preset initialized a missing settings file.");
            VodkaConsolePreset.Apply(settings, preset, "pro");
            if (Texture(settings) != "high" || Texture(defaultSettings) != "medium")
                throw new Exception("Named Pro preparation did not respect the pinned target.");
        }
        File.WriteAllText(otherSettings, initialSettings.Replace("medium\n", "high\n"));
        using (store.BeginPrivateMutation())
        {
            VodkaConsolePreset.Apply(defaultSettings, preset, "pro");
            VodkaConsolePreset.Apply(otherSettings, preset, "pro");
            VodkaConsolePreset.Apply(otherSettings, preset, "x");
            if (Texture(otherSettings) != "high" || Texture(settings) != "high" || Texture(defaultSettings) != "high")
                throw new Exception("Leaving Pro changed another target or reset a preexisting matching setting.");
            VodkaConsolePreset.Apply(settings, preset, "s");
            VodkaConsolePreset.Apply(defaultSettings, preset, "x", legacyReset: true);
            if (Texture(settings) != "default" || Texture(defaultSettings) != "default" || Texture(otherSettings) != "high")
                throw new Exception("Preset cleanup did not stay with the target that received it.");
        }
        File.WriteAllText(settings, initialSettings);
        Reject(() => Annotated(settings, () => false));
        Reject(() => Annotated(Path.Combine(fixture, "missing.ini"), () => true));
        Annotated(settings, () => true);
        if (Texture(settings) != "high" || Texture(defaultSettings) != "default")
            throw new Exception("The idle annotated write did not stay in the named file.");
        store.ApplyNamedSettings(settings, () => true, () =>
            AmericasLauncher.MainWindow.WriteGameValue(settings, "texture_quality", "medium",
                leaseHeld: true, beforeReplace: () => { }));
        if (Texture(settings) != "medium")
            throw new Exception("The existing fixed-list settings edit failed.");
        File.WriteAllText(settings, initialSettings);
        var defaultData = Path.Combine(fixture, "default-data");
        var cache = Path.Combine(fixture, "cache");
        var defaults = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["LARP_DATA_DIR"] = defaultData,
            ["LARP_CACHE_DIR"] = cache
        };
        var environment = new Dictionary<string, string?>(defaults, StringComparer.OrdinalIgnoreCase);
        LaunchService.ApplyNamedVodkaDataRoot(environment, Path.Combine(alex, "data"));
        if (environment["LARP_DATA_DIR"] != Path.Combine(alex, "data")
            || environment["LARP_CACHE_DIR"] != cache || defaults["LARP_DATA_DIR"] != defaultData)
            throw new Exception("Named launch environment leaked into Default or the shared cache.");
        if (!environment.TryGetValue("LARP_MNK_BINDINGS", out var bindings)
            || bindings != Path.Combine(alex, "data", "bindings.ini")
            || defaults.ContainsKey("LARP_MNK_BINDINGS") || File.Exists(bindings))
            throw new Exception("Named controls must use a fresh private bindings path.");
        try
        {
            LaunchService.ApplyNamedVodkaDataRoot(environment, "relative");
            throw new Exception("A relative private data root was accepted.");
        }
        catch (IOException) { }
        File.WriteAllText(Path.Combine(saves, "fixture"), "old");
        var boot = WindowsBootSession.Read() ?? throw new Exception("Unable to read boot identity on verification host.");
        var session = new ProfileWriterSession(Path.Combine(alex, "writer.json"));
        Guid token;
        using (store.BeginPrivateMutation())
            token = session.Begin(boot);
        Blocked(() => Annotated(settings, () => true)); // Persisted session with no queryable job.

        static void Reject(Action operation)
        {
            try { operation(); }
            catch (IOException) { return; }
            throw new Exception("Unsafe operation was accepted.");
        }

        string privateData = Path.Combine(alex, "data");
        Reject(() => ProfileLaunchPaths.Verify(environment, fixture, catalog));
        Reject(() => ProfileLaunchPaths.Verify(environment, fixture, catalog, privateData, Guid.NewGuid()));
        using (store.BeginPrivateMutation())
            ProfileLaunchPaths.Verify(environment, fixture, catalog, privateData, token);
        ProfileLaunchPaths.Verify(defaults, fixture, catalog);
        var alias = Path.Combine(fixture, "alias");
        SaveJunction.Create(alias, privateData);
        try
        {
            Reject(() => Annotated(Path.Combine(alias, "7952987A", "settings.ini"), () => true));
            var child = new ProcessStartInfo { WorkingDirectory = fixture, UseShellExecute = false };
            child.Environment.Clear();
            child.Environment["LARP_DATA_DIR"] = "alias"; // Effective inherited/merged child environment.
            Reject(() => ProfileLaunchPaths.Verify(child.Environment, fixture, catalog));
            child.Environment["LARP_DATA_DIR"] = Path.Combine(alias, "not-created-yet");
            Reject(() => ProfileLaunchPaths.Verify(child.Environment, fixture, catalog));
        }
        finally { SaveJunction.Remove(alias, privateData); }
        if (!LaunchService.NamedVodkaArgumentsAllowed("-skipToIIS")
            || LaunchService.NamedVodkaArgumentsAllowed("-skipToIIS --data other")
            || !LaunchService.NamedVodkaArgumentsAllowed(null))
            throw new Exception("Named play does not preserve the built-in argument allowlist.");
        LaunchService.CheckProfileShellArguments("run \"C:\\Game & Test\\game.exe\" --execute");
        Reject(() => LaunchService.CheckProfileShellArguments("run game.exe & set LARP_DATA_DIR=other"));

        static void Blocked(Action operation)
        {
            try { operation(); }
            catch (IOException ex) when (ex.Message == ProfileWriterSession.Blocked) { return; }
            throw new Exception("Writer recovery incorrectly allowed access.");
        }

        File.WriteAllText(Path.Combine(fixture, "run.cmd"), """
            @echo off
            start "" /b powershell.exe -NoProfile -NonInteractive -Command "$PID | Set-Content pid; for ($i = 0; $i -lt 300 -and -not (Test-Path finish); $i++) { Start-Sleep -Milliseconds 100 }"
            """);
        var start = new ProcessStartInfo(Environment.ProcessPath!) { WorkingDirectory = fixture, UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(GuardedGameChecks).Assembly.Location);
        start.ArgumentList.Add("--named-writer-owner");
        start.ArgumentList.Add(fixture);
        start.ArgumentList.Add(token.ToString("N"));
        using var owner = Process.Start(start) ?? throw new Exception("Could not start synthetic writer owner.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            int pid;
            while (!File.Exists(Path.Combine(fixture, "pid"))
                || !int.TryParse(File.ReadAllText(Path.Combine(fixture, "pid")), out pid))
                await Task.Delay(100, timeout.Token);
            using var writer = Process.GetProcessById(pid);
            if (GuardedGameJob.QueryEmpty(token) != false) throw new Exception("Live descendant was not observed.");
            Reject(() => Annotated(settings, () => true));
            owner.Kill();
            await owner.WaitForExitAsync(timeout.Token);
            var jobAfterKill = GuardedGameJob.QueryEmpty(token);
            if (writer.HasExited || jobAfterKill == true)
                throw new Exception("The synthetic writer did not survive its owner, or its job incorrectly appeared empty.");
            using (var mutation = store.BeginPrivateMutation())
            {
                Blocked(() => mutation.VerifyTarget(saves));
                mutation.VerifyTarget(other);
            }
            Reject(() => ProfileLaunchPaths.Verify(environment, fixture, catalog));
            Reject(() => Annotated(settings, () => true));
            if (File.ReadAllText(settings) != initialSettings)
                throw new Exception("A blocked settings write changed the named file.");
            File.WriteAllText(Path.Combine(fixture, "finish"), "");
            await writer.WaitForExitAsync(timeout.Token);
        }
        finally
        {
            File.WriteAllText(Path.Combine(fixture, "finish"), "");
            if (!owner.HasExited)
            {
                owner.Kill();
                await owner.WaitForExitAsync();
            }
        }

        using (var mutation = store.BeginPrivateMutation())
        {
            // Inject a missing job query to test the uncertainty rule even if Windows
            // still permits reopening a now-empty job on this machine.
            Blocked(() => session.Recover(boot, _ => null, () => { }));
            session.Recover(boot with { KernelStartRecord = Math.Abs(boot.ColdBootRecord) + 1, ColdBootRecord = Math.Abs(boot.ColdBootRecord) + 2 },
                GuardedGameJob.QueryEmpty, () => ProfileSaveReplacement.Recover(saves));
            mutation.VerifyTarget(saves);
            var staged = saves + ".new";
            Directory.CreateDirectory(staged);
            File.WriteAllText(Path.Combine(staged, "fixture"), "replacement");
            string aside = saves + ".replaced." + Guid.NewGuid().ToString("N");
            File.WriteAllText(saves + ".replacement.json", System.Text.Json.JsonSerializer.Serialize(new
            {
                Ready = Path.GetFileName(staged), Aside = Path.GetFileName(aside),
                OriginalHash = SaveScanner.ContentHash(saves), ReplacementHash = SaveScanner.ContentHash(staged)
            }));
            Directory.Move(saves, aside);
            if (!ProfileSaveReplacement.CanOffer(saves) || ProfileSaveReplacement.CanOffer(Path.Combine(alex, "missing")))
                throw new Exception("Save-tool discovery omitted a journaled target or accepted an unexplained absence.");
            var zip = Path.Combine(fixture, "import.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            using (var output = new StreamWriter(archive.CreateEntry("saves/fixture").Open()))
                output.Write("replacement");
            mutation.ReplaceFromZip(zip, saves, ".replaced", () => ProfileSaveReplacement.CanOffer(saves));
            if (File.ReadAllText(Path.Combine(saves, "fixture")) != "replacement" || !Directory.Exists(other))
                throw new Exception("Named replacement retry changed the wrong target.");
            if (!Directory.GetDirectories(Path.GetDirectoryName(saves)!, "saves.replaced.*")
                .Any(folder => File.ReadAllText(Path.Combine(folder, "fixture")) == "old"))
                throw new Exception("The original progression was not preserved through recovery and ZIP replacement.");
        }

        var historyPath = Path.Combine(alex, "backups");
        Directory.CreateDirectory(historyPath);
        var first = new SaveBackupStore(historyPath);
        var second = new SaveBackupStore(historyPath);
        var pendingDeletion = Path.Combine(historyPath, "backup-fixture.zip.deleting");
        File.WriteAllText(pendingDeletion, "rotation");
        store.UseBackupHistory(first, () =>
        {
            Task.Run(() => Reject(() => new SharedSaves(Path.Combine(fixture, "shared-saves"))
                .UseBackupHistory(second, second.List))).GetAwaiter().GetResult();
            if (!File.Exists(pendingDeletion)) throw new Exception("Concurrent history swept a staged rotation.");
            return true;
        });
        store.UseBackupHistory(second, second.List);
        if (File.Exists(pendingDeletion)) throw new Exception("History did not sweep after the rotation lease was released.");
        var linkedHistory = Path.Combine(blair, "backups");
        SaveJunction.Create(linkedHistory, historyPath);
        try { Reject(() => store.UseBackupHistory(new SaveBackupStore(linkedHistory), () => true)); }
        finally { SaveJunction.Remove(linkedHistory, historyPath); }

        bool pinned = true;
        bool applied = false;
        using (store.BeginPrivateMutation())
            Reject(() => store.ApplyNamedSettings(settings, () => pinned, () => applied = true));
        if (applied) throw new Exception("Queued settings were applied during play.");
        pinned = false;
        Reject(() => store.ApplyNamedSettings(settings, () => pinned, () => applied = true));
        if (applied) throw new Exception("A stale settings target was applied.");
        pinned = true;
        store.ApplyNamedSettings(settings, () => pinned, () => File.WriteAllText(settings, "queued"));
        if (File.ReadAllText(settings) != "queued") throw new Exception("Pinned settings did not apply when idle.");

        List<SaveBackupStore.Entry> history = [new() { Source = "Vodka" }, new() { Source = "Darner" }];
        if (AmericasLauncher.MainWindow.IndependentHistory(history, true).Single().Source != "Darner"
            || AmericasLauncher.MainWindow.IndependentHistory(history, false).Count != 2)
            throw new Exception("Named history exposed Default or hid unrelated backups.");
        var now = DateTime.UtcNow;
        AmericasLauncher.MainWindow.ScannedSource Source(string label, double progress, DateTime time) =>
            new(new(label, null, fixture, false, null),
                new([new("SARC0001", 1, label, time, progress, false)], time, progress, label, 1, 1, time), null);
        var vodka = Source("Vodka", .2, now);
        var darner = Source("Darner", .8, now.AddDays(-1));
        var named = Source("Alex", .1, now);
        if (AmericasLauncher.MainWindow.PickBestSave([vodka, darner], false) != darner
            || AmericasLauncher.MainWindow.PickBestSave([vodka, darner], true) != vodka
            || AmericasLauncher.MainWindow.PickBestSave([vodka, darner], false, named) != named)
            throw new Exception("Default backup priority or named session attribution changed.");
        Console.WriteLine("Named settings integration and all five review regression checks passed.");
    }

    // The lease handover (GuardedGameJob with a lease). A separate owner process plays the launcher: it takes the
    // play lease, starts the guarded wrapper with the lease handed over, and is then killed. The wrapper starts a
    // runner, which starts its replacement with ordinary handle inheritance and exits, as Vodka's in-game relaunch
    // does (Rust Command::spawn, like .NET Process.Start, inherits handles).
    //  1. After the owner is gone, a second instance cannot take the lease while the replacement runs.
    //  2. A normal exit and a killed writer both free the lease.
    //  3. The replacement outlives the first runner and still holds the lease: no writer runs without it.
    // A writer record that says the writer holds the lease is recovered without a job query or a restart.
    internal static async Task RunLeaseHandoverAsync(string fixture)
    {
        Directory.CreateDirectory(fixture);
        var root = Path.Combine(fixture, "shared-saves");
        var second = new SharedSaves(root);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        bool LeaseFree()
        {
            try { using var mutation = second.BeginPrivateMutation(); return true; }
            catch (SharedSaves.LeaseBusyException) { return false; }
        }

        async Task WaitFreeAsync(string message)
        {
            for (int i = 0; i < 50 && !LeaseFree(); i++) await Task.Delay(100, timeout.Token);
            if (!LeaseFree()) throw new Exception(message);
        }

        async Task<Process> ReplacementRunningAsync(string run)
        {
            File.Delete(Path.Combine(fixture, run + ".finish"));
            using var owner = SpawnSelf(fixture, "--lease-owner", fixture, run);
            var pidFile = Path.Combine(fixture, run + ".first");
            while (!File.Exists(pidFile) || !int.TryParse(File.ReadAllText(pidFile), out _))
            {
                if (owner.HasExited) throw new Exception("The lease owner exited before starting its writer: " + owner.ExitCode);
                await Task.Delay(100, timeout.Token);
            }
            using var first = Process.GetProcessById(int.Parse(File.ReadAllText(pidFile)));
            if (LeaseFree()) throw new Exception("The lease was free while the owner and writer were running.");
            owner.Kill();
            await owner.WaitForExitAsync(timeout.Token);
            if (LeaseFree()) throw new Exception("The lease was released by owner exit.");
            File.WriteAllText(Path.Combine(fixture, run + ".replace"), "");
            await first.WaitForExitAsync(timeout.Token);
            var replacementFile = Path.Combine(fixture, run + ".replacement");
            while (!File.Exists(replacementFile) || !int.TryParse(File.ReadAllText(replacementFile), out _))
                await Task.Delay(100, timeout.Token);
            var replacement = Process.GetProcessById(int.Parse(File.ReadAllText(replacementFile)));
            if (replacement.HasExited) throw new Exception("The replacement did not outlive the owner and the first runner.");
            if (LeaseFree()) throw new Exception("The lease was released while the replacement writer was still running.");
            var target = HandoverSaves(fixture, run);
            using var peer = SpawnSelf(fixture, "--private-mutation", Path.Combine(fixture, "shared-saves"),
                target + ".staged", target, "replace");
            await peer.WaitForExitAsync(timeout.Token);
            if (peer.ExitCode != LockUnavailable || File.ReadAllText(Path.Combine(target, "slot")) != "original"
                || File.ReadAllText(Path.Combine(target + ".test-initial", "slot")) != "backup"
                || File.ReadAllText(Path.Combine(target + ".staged", "slot")) != "staged")
                throw new Exception("A second launcher changed progression or backup data during the handover.");
            return replacement;
        }

        using (var replacement = await ReplacementRunningAsync("normal"))
        {
            File.WriteAllText(Path.Combine(fixture, "normal.finish"), "");
            await replacement.WaitForExitAsync(timeout.Token);
            await WaitFreeAsync("A normal writer exit did not free the lease.");
            using var mutation = second.BeginPrivateMutation();
            var saves = HandoverSaves(fixture, "normal");
            mutation.VerifyTarget(saves);
            if (File.Exists(HandoverRecord(saves)))
                throw new Exception("The handed-off writer marker was not recovered through the save tool.");
        }
        Console.WriteLine("Passed lease held after the owner exits, through a replacement, and freed on normal exit");

        using (var replacement = await ReplacementRunningAsync("crash"))
        {
            replacement.Kill();
            await replacement.WaitForExitAsync(timeout.Token);
            await WaitFreeAsync("A killed writer did not free the lease.");
        }
        Console.WriteLine("Passed lease freed when the writer is killed");

        var boot = WindowsBootSession.Read() ?? throw new Exception("Unable to read boot identity on verification host.");
        var held = new ProfileWriterSession(Path.Combine(fixture, "held-writer.json"));
        var unheld = new ProfileWriterSession(Path.Combine(fixture, "unheld-writer.json"));
        using (second.BeginPrivateMutation())
        {
            held.ConfirmLeaseHandover(held.Begin(boot));
            unheld.Begin(boot);
        }
        static void Blocked(Action action)
        {
            try { action(); }
            catch (IOException ex) when (ex.Message == ProfileWriterSession.Blocked) { return; }
            throw new Exception("Uncertain or live writer recovery was allowed.");
        }
        Blocked(() => held.Recover(boot, _ => null, () => { }));
        using (second.BeginPrivateMutation())
        {
            bool recovered = false;
            Blocked(() => held.Recover(boot, _ => false, () => { }, leaseHeld: true));
            held.Recover(boot, _ => null, () => recovered = true, leaseHeld: true);
            if (!recovered || File.Exists(Path.Combine(fixture, "held-writer.json")))
                throw new Exception("A writer that held the lease was not recovered once the lease was free.");
            try
            {
                unheld.Recover(boot, _ => null, () => { }, leaseHeld: true);
                throw new Exception("A writer record without the lease skipped the job query and restart rule.");
            }
            catch (IOException ex) when (ex.Message == ProfileWriterSession.Blocked) { }
        }
        Console.WriteLine("Passed writer recovery without a restart when the writer held the lease, old rule otherwise");

        var interrupted = new ProfileWriterSession(Path.Combine(fixture, "interrupted-writer.json"));
        using var play = second.BeginVerifiedPlay("vodka", "Vodka", null);
        var token = interrupted.Begin(boot);
        var start = LeaseWrapper(fixture, "failed");
        using (var invalid = new Microsoft.Win32.SafeHandles.SafeFileHandle(IntPtr.Zero, ownsHandle: false))
        using (var failed = new GuardedGameJob(token, invalid, () => throw new Exception("Invalid transfer was confirmed.")))
        {
            try { using var process = failed.Start(start); throw new Exception("Invalid lease resumed the wrapper."); }
            catch (Win32Exception) { }
            await failed.WaitForExitAsync().WaitAsync(timeout.Token);
        }
        using (var abandoned = new GuardedGameJob(token, SharedSaves.LeaseOf(play),
            () => throw new IOException("Interrupted handover persistence.")))
        {
            try { using var process = abandoned.Start(start); throw new Exception("Interrupted handover resumed the wrapper."); }
            catch (IOException ex) when (ex.Message == "Interrupted handover persistence.") { }
            await abandoned.WaitForExitAsync().WaitAsync(timeout.Token);
        }
        if (File.Exists(Path.Combine(fixture, "failed.first")))
            throw new Exception("A failed or interrupted handover ran the writer.");
        Blocked(() => interrupted.Recover(boot, _ => null, () => { }, leaseHeld: true));
        Console.WriteLine("Passed failed duplication and interrupted confirmation keep the wrapper from running");
    }

    // The launcher's part: take the play lease, hand it over with the guarded job, wait to be killed.
    internal static async Task RunLeaseOwnerAsync(string fixture, string run)
    {
        using var play = new SharedSaves(Path.Combine(fixture, "shared-saves")).BeginVerifiedPlay("vodka", "Vodka", null);
        var saves = HandoverSaves(fixture, run);
        foreach (var (path, value) in new[] { (saves, "original"), (saves + ".test-initial", "backup"), (saves + ".staged", "staged") })
        {
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "slot"), value);
        }
        var writer = new ProfileWriterSession(HandoverRecord(saves));
        var boot = WindowsBootSession.Read() ?? throw new Exception("Unable to read boot identity on verification host.");
        var token = writer.Begin(boot);
        using var job = new GuardedGameJob(token, SharedSaves.LeaseOf(play), () => writer.ConfirmLeaseHandover(token));
        using var wrapper = job.Start(LeaseWrapper(fixture, run));
        await job.WaitForExitAsync();
    }

    private static string HandoverSaves(string fixture, string run) =>
        Path.Combine(fixture, "save-profiles", new Guid(run == "normal" ? 1 : 2, 0, 0, new byte[8]).ToString("N"), "data", "7952987A", "saves");

    private static string HandoverRecord(string saves) =>
        Path.GetFullPath(Path.Combine(saves, "..", "..", "..", "writer.json"));

    private static ProcessStartInfo LeaseWrapper(string fixture, string run)
    {
        var self = SelfStart(fixture, "--lease-runner", fixture, run, "first");
        return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            "/v:off /d /c \"\"%AL_EXE%\" %AL_ARGS% >>\"%AL_LOG%\" 2>&1\"")
        {
            WorkingDirectory = fixture, CreateNoWindow = true, UseShellExecute = false,
            Environment =
            {
                ["AL_EXE"] = self.FileName,
                ["AL_ARGS"] = string.Join(' ', self.ArgumentList.Select(a => "\"" + a + "\"")),
                ["AL_LOG"] = Path.Combine(fixture, run + ".log")
            }
        };
    }

    // The runner's part: the first starts its replacement (inheriting handles) and exits; the replacement waits.
    internal static async Task RunLeaseRunnerAsync(string fixture, string run, string role)
    {
        File.WriteAllText(Path.Combine(fixture, run + "." + role), Environment.ProcessId.ToString());
        if (role is "first" or "intermediate")
        {
            if (role == "first")
            {
                for (int i = 0; i < 150 && !File.Exists(Path.Combine(fixture, run + ".replace")); i++) await Task.Delay(100);
                if (!File.Exists(Path.Combine(fixture, run + ".replace"))) return;
            }
            using var replacement = Process.Start(SelfStart(fixture, "--lease-runner", fixture, run,
                role == "first" ? "intermediate" : "replacement"))
                ?? throw new Exception("Could not start the replacement runner.");
            return;
        }
        for (int i = 0; i < 300 && !File.Exists(Path.Combine(fixture, run + ".finish")); i++) await Task.Delay(100);
    }

    private static ProcessStartInfo SelfStart(string fixture, params string[] args)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { WorkingDirectory = fixture, UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(GuardedGameChecks).Assembly.Location);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return start;
    }

    private static Process SpawnSelf(string fixture, params string[] args) =>
        Process.Start(SelfStart(fixture, args)) ?? throw new Exception("Could not start " + args[0] + ".");

    internal static async Task RunNamedOwnerAsync(string fixture, Guid token)
    {
        using var lease = new SharedSaves(Path.Combine(fixture, "shared-saves")).BeginPrivateMutation();
        using var job = new GuardedGameJob(token);
        using var wrapper = job.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c run.cmd")
        {
            WorkingDirectory = fixture, CreateNoWindow = true, UseShellExecute = false
        });
        await job.WaitForExitAsync();
    }
}

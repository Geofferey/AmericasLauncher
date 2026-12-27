// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

using static StorageFixture;

internal static partial class StorageChecks
{
    internal static void Inventory()
    {
        using var f = new StorageFixture();
        var continued = new RunnerProfile { Id = RunnerIds.VodkaContinued, IsNew = false };
        RunnerProfile[] profiles = [continued, f.Vodka];
        var registry = new RunnerRegistry([.. profiles, f.Custom]);
        var profileIds = profiles.Select(p => p.Id).ToArray();
        var cnfIds = registry.Cards.Where(card => card.Cnf != null).Select(card => card.Definition.Id);
        var expected = profileIds.Concat(cnfIds).Append(RunnerIds.Coroq).Append(f.Custom.Id).ToArray();
        var actual = f.Paths.Inventory(registry).Select(entry => entry.RunnerId).ToArray();
        Check(actual.Distinct().Count() == actual.Length && actual.Order().SequenceEqual(expected.Order()),
            "Storage lists each configured build and package once");
        Check(actual.Where(profileIds.Contains).SequenceEqual(profileIds), "Storage preserves the configured profile order");
    }

    internal static async Task BuildRemoval()
    {
        using var f = new StorageFixture();
        var source = f.CustomSource;
        var release = f.CustomRelease;
        var built = f.Put(Path.Combine(source, "built.exe"));
        var packaged = f.Put(Path.Combine(release, "release.exe"));
        var save = f.Put(Path.Combine(source, "data", "save"));
        var sourcePlan = f.Plan(f.Custom.Id, StorageTarget.Source);
        Check(RunnerStorageService.CheckConfirmation(confirmed: false, isBusy: () => throw new Exception("cancelled"))
            == StorageBlockReason.Cancelled, "cancellation takes priority over busy checks");
        Check(RunnerStorageService.CheckConfirmation(confirmed: true, isBusy: () => true)
            == StorageBlockReason.Busy, "busy after consent");
        Check(RunnerStorageService.CheckConfirmation(confirmed: true, isBusy: () => false)
            == StorageBlockReason.None, "idle after consent");
        RunnerService.CustomRunnersRoot = f.At("elsewhere");
        var other = f.Put(f.At("elsewhere", "sources", f.Custom.Id, "other.exe"));
        Check((await f.Storage.RemoveAsync(sourcePlan, RemovalMode.RemoveAll)).Reason == StorageBlockReason.Changed
            && File.Exists(other) && File.Exists(built), "path change rejects stale plan");
        RunnerService.CustomRunnersRoot = f.At("runners");
        f.Config.PlayerRunnerFolders.Add(source);
        Check((await f.Storage.RemoveAsync(sourcePlan, RemovalMode.RemoveAll)).Reason == StorageBlockReason.PlayerCopy && File.Exists(built), "ownership rechecked");
        f.Config.PlayerRunnerFolders.Clear();
        Check((await f.Storage.RemoveAsync(sourcePlan, RemovalMode.KeepPlayerFiles)).Reason == StorageBlockReason.None, "confirmed removal");
        Check(!File.Exists(built) && File.Exists(packaged) && File.Exists(save), "keep source data and independent release");
    }

    internal static async Task VodkaCache()
    {
        using var f = new StorageFixture();
        var pipeline = f.Put(f.At("pipeline", "file"));
        var cache = f.Put(f.At("moved", "cache", "shader"));
        var vodkaShader = f.Put(f.At("vodka-data", "cache", "shader"));
        var vodkaData = f.Put(f.At("vodka-data", "data", "save"));
        Check(RunnerService.ReleaseDir(f.Vodka) == f.At("vodka") && RunnerService.VodkaModsDirectory == f.At("vodka", "mods")
            && RunnerService.SeparateDataRoot(f.Vodka) == f.At("vodka-data"), "Vodka release and data can differ");
        Check((await f.Storage.RemoveAsync(f.Plan(f.Vodka.Id, StorageTarget.Cache), RemovalMode.RemoveAll)).Reason == StorageBlockReason.None, "clear Vodka cache");
        Check(!File.Exists(vodkaShader) && File.Exists(vodkaData) && File.Exists(pipeline) && File.Exists(cache), "cache cleanup isolated");

        f.Storage.UseVodkaDataFolder(RunnerService.VodkaReleaseDir);
        f.Put(f.At("vodka", "vodka.exe"));
        Check(RunnerService.VodkaRootDirectory == RunnerService.VodkaReleaseDir
            && f.Storage.PlanRemoval(new(f.Vodka.Id, StorageTarget.Release)).Allowed,
            "Vodka can use the release folder for its own data");
    }

    private static async Task CheckVodkaOverlap(StorageFixture f, RemovalPlan plan, string exe, string save)
    {
        var original = RunnerService.VodkaInstallDir;
        var vodka = new StorageRequest(RunnerIds.Vodka, StorageTarget.Release);
        try
        {
            foreach (var release in new[] { plan.Folder, Path.GetDirectoryName(plan.Folder)!, Path.GetDirectoryName(save)! })
            {
                RunnerService.VodkaInstallDir = release;
                var result = await f.Storage.RemoveAsync(plan, RemovalMode.RemoveAll);
                Check(result.Reason == StorageBlockReason.Overlap && !f.Storage.PlanRemoval(vodka).Allowed
                    && File.Exists(exe) && File.Exists(save), $"overlapping Vodka release protects both installations at {release}");
            }
        }
        finally { RunnerService.VodkaInstallDir = original; }
    }

    internal static async Task CoroqRemoval()
    {
        var request = new StorageRequest(RunnerIds.Coroq, StorageTarget.Installation);
        var configured = new RunnerProfile { Id = RunnerIds.Coroq, IsNew = false };
        using var f = new StorageFixture(extraProfile: configured);
        var root = f.At("local", "coroq");
        var engine = f.Put(Path.Combine(root, "native", "coroq-engine.exe"));
        var save = f.Put(Path.Combine(root, "data", "save"));
        var row = (await f.Storage.InventoryAsync()).Single(e => e.RunnerId == request.RunnerId);
        var plan = f.Storage.GetRowRemovalOptions(row).Available.Single();
        Check(plan.Request == request && plan.Folder == root && plan.CanKeepPlayerFiles && f.Storage.CanRemoveFromCard(request),
            "Coroq card and single storage row offer the same installation");
        await CheckVodkaOverlap(f, plan, engine, save);
        f.Config.PlayerRunnerFolders.Add(root);
        Check(!(await f.Storage.RemoveAsync(plan, RemovalMode.RemoveAll)).Allowed && File.Exists(engine)
            && File.Exists(save), "Coroq rechecks player ownership");
        f.Config.PlayerRunnerFolders.Clear();
        Check((await f.Storage.RemoveAsync(plan, RemovalMode.KeepPlayerFiles)).Allowed && !File.Exists(engine)
            && File.Exists(save), "Coroq uninstall keeps saves");
        Check(!f.Storage.CanRemoveFromCard(request) && f.Storage.GetRowRemovalOptions(row).Available.Length == 0
            && !f.Storage.CanRemoveBuild(configured), "retained Coroq data cannot be uninstalled again");
    }

    internal static async Task ChronoFelonRemoval()
    {
        using var f = new StorageFixture();
        var request = new StorageRequest(RunnerIds.ChronoFelon, StorageTarget.Installation);
        var root = f.At("local", "AmericasLauncher", "chrono-felon");
        Check(!f.Storage.CanRemoveFromCard(request), "ChronoFelon has nothing to uninstall before a download");
        var older = f.Put(Path.Combine(root, "v1", ChronoFelonService.Exe));
        var exe = f.Put(Path.Combine(root, "v2", ChronoFelonService.Exe));
        var sibling = f.Put(f.At("local", "AmericasLauncher", "settings.json"));
        f.Config.ChronoFelonTag = "v2";
        var plan = f.Plan(request.RunnerId, request.Target);
        Check(plan.Folder == root && !plan.CanKeepPlayerFiles && f.Storage.CanRemoveFromCard(request),
            "ChronoFelon card offers its downloads alone");
        f.Config.PlayerRunnerFolders.Add(root);
        Check((await f.Storage.RemoveAsync(plan, RemovalMode.RemoveAll)).Reason == StorageBlockReason.PlayerCopy
            && File.Exists(exe) && f.Config.ChronoFelonTag == "v2", "ChronoFelon rechecks player ownership");
        f.Config.PlayerRunnerFolders.Clear();
        Check((await f.Storage.RemoveAsync(plan, RemovalMode.RemoveAll)).Allowed && !File.Exists(exe) && !File.Exists(older)
            && File.Exists(sibling) && f.Config.ChronoFelonTag == "", "ChronoFelon uninstall removes every release and forgets its tag");
    }

    internal static async Task ContinuedRemoval()
    {
        var profile = new RunnerProfile { Id = RunnerIds.VodkaContinued, IsNew = false };
        using var f = new StorageFixture(extraProfile: profile);
        var root = f.At("local", "vodka-continued");
        var exe = f.Put(Path.Combine(root, "vodka-continued.exe"));
        var save = f.Put(Path.Combine(root, "data", "save"));
        var mod = f.Put(Path.Combine(root, "mods", "mod"));
        var shader = f.Put(Path.Combine(root, "cache", "shader"));
        var row = (await f.Storage.InventoryAsync()).Single(e => e.RunnerId == profile.Id);
        var options = f.Storage.GetRowRemovalOptions(row);
        var plan = options.Available.Single();
        Check(row.Location == root && row.Bytes == TotalBytes(exe, save, mod, shader)
            && plan.Request.Target == StorageTarget.Release && plan.CanKeepPlayerFiles && options.Blocked.Length == 0
            && f.Storage.CanRemoveBuild(profile), "Continued counts its shared release and data folder once");
        Check(!f.Storage.PlanRemoval(new(profile.Id, StorageTarget.Source)).Allowed,
            "Continued cannot delete its data through source cleanup");
        await CheckVodkaOverlap(f, plan, exe, save);
        f.Storage.SetPipelineCache(root);
        Check(!f.Storage.PlanRemoval(new("", StorageTarget.PipelineCache)).Allowed,
            "pipeline cleanup cannot remove the Continued installation");
        f.Storage.SetPipelineCache(f.At("pipeline"));
        var cache = f.Plan(profile.Id, StorageTarget.Cache);
        Check(cache.Folder == Path.GetDirectoryName(shader) && (await f.Storage.RemoveAsync(cache, RemovalMode.RemoveAll)).Allowed
            && !File.Exists(shader) && File.Exists(exe) && File.Exists(save) && File.Exists(mod), "Continued cache cleanup is isolated");
        Check(plan.Folder == root && (await f.Storage.RemoveAsync(plan, RemovalMode.KeepPlayerFiles)).Allowed
            && !File.Exists(exe) && File.Exists(save) && File.Exists(mod), "Continued uninstall keeps data and mods");
        Check(!f.Storage.CanRemoveBuild(profile) && f.Storage.GetRowRemovalOptions(row).Available.Length == 0
            && !(await f.Storage.RemoveAsync(plan, RemovalMode.RemoveAll)).Allowed && File.Exists(save) && File.Exists(mod),
            "a stale Continued release cannot delete retained player files");
    }

    internal static void LegacyOwnership()
    {
        using var f = new StorageFixture();
        f.Config.CnfCommunityTag = "manual";
        f.Put(Path.Combine(f.CommunityFolder, "bin", "larp.exe"));
        f.Put(Path.Combine(f.CommunityFolder, "series-x.cmd"));
        Check(f.Storage.PlanRemoval(new(RunnerIds.CnfCommunity, StorageTarget.Installation)).Reason == StorageBlockReason.PlayerCopy,
            "legacy manual tag protects the default installation");

        f.Config.DarnerFolder = f.At("game");
        f.Put(f.At("game", "darner.exe"));
        var exeOnly = new StorageRequest(RunnerIds.Darner, StorageTarget.Executable);
        Check(!f.Storage.CanRemoveFromCard(exeOnly) && f.Storage.PlanRemoval(exeOnly).Allowed, "legacy EXE only in gear menu");
    }

    internal static void AdoptOriginalCnf()
    {
        using var f = new StorageFixture();
        var original = f.At("home", "CNF-Larp");
        f.Put(f.At("home", "imported", "bin", "larp.exe"));
        f.Put(f.At("home", "imported", "series-s.cmd"));
        f.Storage.RenameOriginalCnf(f.Storage.PlanOriginalCnfRename(f.At("home", "imported"))!);
        f.Storage.UseCnfFolder(CnfRunner.Original, original, adopted: true);
        f.Config.CnfTag = "v1";
        Check(!f.Storage.PlanRemoval(new(RunnerIds.CnfOriginal, StorageTarget.Installation)).Allowed
            && f.Config.PlayerRunnerFolders.Contains(original), "renamed manual install with detected version stays protected");
    }

    internal static async Task CommunityRemoval()
    {
        using var f = new StorageFixture();
        var community = new StorageRequest(RunnerIds.CnfCommunity, StorageTarget.Installation);
        var cnf = f.CommunityFolder;
        var cnfCache = f.Put(Path.Combine(cnf, "cache", "entry"));
        Check(!f.Storage.PlanRemoval(community).Allowed && f.Storage.PlanRemoval(new(community.RunnerId, StorageTarget.Cache)).Allowed,
            "cache alone is not a build");
        var exe = f.Put(Path.Combine(cnf, "bin", "larp.exe"));
        f.Put(Path.Combine(cnf, "series-x.cmd"));
        var cnfSave = f.Put(Path.Combine(cnf, "data", "title", "saves", "slot"));
        f.Config.CnfCommunityTag = "v1";
        f.Config.CnfAmdFolder = cnf;
        Check(!f.Storage.PlanRemoval(community).Allowed, "two runners share the same location");
        f.Config.CnfAmdFolder = "";
        var cnfPlan = f.Plan(community.RunnerId, community.Target);
        Check((await f.Storage.RemoveAsync(cnfPlan, RemovalMode.KeepPlayerFiles)).Reason == StorageBlockReason.None && File.Exists(cnfSave)
            && !File.Exists(exe) && !File.Exists(cnfCache) && f.Config.CnfCommunityTag == "", "CNF keep player files and forget tag");
    }

    internal static async Task DarnerRemoval()
    {
        using var f = new StorageFixture();
        var gameFile = f.Put(f.At("game", "game.exe"));
        f.Config.DarnerFolder = f.Config.GameFolder;
        var exeOnly = new StorageRequest(RunnerIds.Darner, StorageTarget.Executable);
        Check(f.Storage.PlanRemoval(exeOnly).Reason == StorageBlockReason.Missing && !f.Storage.CanRemoveFromCard(exeOnly),
            "game folder alone does not make Darner removable");
        var darner = f.Put(f.At("game", "darner.exe"));
        var localSave = f.Put(f.At("local", "darner", "data", "save"));
        f.Config.LauncherInstalledDarnerExe = darner;
        Check(f.Storage.CanRemoveFromCard(exeOnly), "recorded EXE on card");
        f.Config.PlayerRunnerFolders.Add(f.Config.GameFolder);
        var protectedExe = f.Storage.PlanRemoval(exeOnly);
        Check(protectedExe.Reason == StorageBlockReason.PlayerCopy && !f.Storage.CanRemoveFromCard(exeOnly),
            "player protection takes priority over a recorded EXE");
        f.Config.PlayerRunnerFolders.Clear();
        Check(f.Storage.CanRemoveFromCard(exeOnly) && f.Config.LauncherInstalledDarnerExe == darner,
            "recorded Darner becomes removable again when player protection clears");
        var exePlan = f.Plan(exeOnly.RunnerId, exeOnly.Target);
        f.Config.GameExe = darner;
        Check(!f.Storage.PlanRemoval(exeOnly).Allowed, "never delete configured game executable");
        f.Config.GameExe = gameFile;
        Check((await f.Storage.RemoveAsync(exePlan, RemovalMode.RemoveAll)).Reason == StorageBlockReason.None && File.Exists(gameFile)
            && File.Exists(localSave) && !File.Exists(darner), "EXE only keeps game and local files");
        var localOnly = f.Plan(RunnerIds.Darner, StorageTarget.Installation);
        f.Put(darner);
        Check((await f.Storage.RemoveAsync(localOnly, RemovalMode.RemoveAll)).Reason == StorageBlockReason.Changed
            && File.Exists(darner) && File.Exists(localSave), "new EXE after consent invalidates local-only removal");
        var all = f.Plan(RunnerIds.Darner, StorageTarget.Installation);
        Check((await f.Storage.RemoveAsync(all, RemovalMode.RemoveAll)).Reason == StorageBlockReason.None && File.Exists(gameFile)
            && !File.Exists(localSave) && !File.Exists(darner) && f.Config.DarnerFolder == "", "full uninstall scoped to runner files");

        var externalDarner = f.Put(f.At("external-darner", "darner.exe"));
        f.Config.LauncherInstalledDarnerExe = darner;
        f.Storage.UsePlayerFolder(RunnerIds.Darner, Path.GetDirectoryName(externalDarner)!);
        Check(f.Config.LauncherInstalledDarnerExe == "" && f.Paths.Executable(RunnerIds.Darner) == externalDarner
            && f.Storage.PlanRemoval(exeOnly).Reason == StorageBlockReason.PlayerCopy
            && !f.Storage.CanRemoveFromCard(exeOnly) && File.Exists(externalDarner),
            "adopting an external Darner clears the download record and protects the file");
    }
}

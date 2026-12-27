// SPDX-License-Identifier: GPL-2.0-only

StorageChecks.Inventory();
StorageChecks.PathGuards();
await StorageChecks.SourceAndRelease();
await StorageChecks.BuildRemoval();
await StorageChecks.VodkaCache();
await StorageChecks.CoroqRemoval();
await StorageChecks.ChronoFelonRemoval();
await StorageChecks.ContinuedRemoval();
StorageChecks.LegacyOwnership();
StorageChecks.AdoptOriginalCnf();
await StorageChecks.CommunityRemoval();
await StorageChecks.DarnerRemoval();
await StorageChecks.ExecutablePlanChanges();
await StorageChecks.FolderPlanChanges();
await StorageChecks.MovePublicationFailure();
await StorageChecks.DarnerMove();
await StorageChecks.ExecutableMove();
await StorageChecks.FoxHoundMove();
await StorageChecks.MiniXsMove();
await StorageChecks.MissingMiniXs();
await StorageChecks.VodkaGuards();
await StorageChecks.VodkaMove();
StorageChecks.OriginalCnfRename();
await StorageChecks.CnfGuards();
await StorageChecks.CnfMove();
await StorageChecks.CoolStart();
await StorageChecks.SharedProgress();

// SPDX-License-Identifier: GPL-2.0-only
using AmericasLauncher.Services;

string root = Path.Combine(Path.GetTempPath(), "al-save-profiles-" + Guid.NewGuid().ToString("N"));
var store = new SaveProfiles(root);
Require(store.Read().Selected == null, "Default on first use");
var alex = store.Create(" Alex ");
store.Select(alex.Id);
var blair = store.Create("Blair");
Require(store.DataRoot(alex.Id) != store.DataRoot(blair.Id), "Private roots");
Require(Directory.Exists(store.DataRoot(alex.Id)), "Published root");
Require(!Directory.EnumerateFileSystemEntries(store.DataRoot(alex.Id)).Any(), "Fresh progression");
store.Rename(alex.Id, "Alex Two");
Require(new SaveProfiles(root).Read().Selected == alex.Id, "Selection persists");
Require(new SaveProfiles(root).Read().Profiles.Single(p => p.Id == alex.Id).Name == "Alex Two", "Rename preserves ID");
foreach (string invalid in new[] { "", "Default", "CON", "LPT1.txt", "Alex Two", "alex two", "../bad", "Ends." })
    Reject(() => store.Create(invalid));
Reject(() => store.Select(Guid.NewGuid()));
Require(store.Read().Selected == alex.Id, "Rejected selection never falls back");
store.Select(null);
Require(store.Read().Selected == null, "Explicit Default");
File.Move(Path.Combine(root, "profiles.json"), Path.Combine(root, "catalog-backup.json"));
Reject(() => store.Read());
Console.WriteLine("Save profile catalog checks passed.");

static void Require(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

static void Reject(Action action)
{
    try { action(); }
    catch (IOException) { return; }
    throw new Exception("Expected rejection.");
}

var sessionRoot = Path.Combine(root, "sessions");
Directory.CreateDirectory(sessionRoot);
var boot = new ProfileWriterSession.Boot(90, 100);
var reboot = new ProfileWriterSession.Boot(190, 200);
var writer = new ProfileWriterSession(Path.Combine(sessionRoot, "alex.json"));
var other = new ProfileWriterSession(Path.Combine(sessionRoot, "blair.json"));
var active = writer.Begin(boot);
foreach (bool? evidence in new bool?[] { null, false })
{
    Reject(() => writer.Recover(boot, _ => evidence, () => throw new Exception("Premature recovery")));
    other.Recover(boot, _ => evidence, () => throw new Exception("Unrelated profile blocked"));
}
Reject(() => writer.Recover(boot with { ColdBootRecord = 200 }, _ => null, () => { }));
Reject(() => writer.Recover(reboot with { ColdBootRecord = 100 }, _ => null, () => { }));
Reject(() => writer.Recover(reboot with { ColdBootRecord = -200 }, _ => null, () => { }));
Reject(() => writer.Recover(reboot, _ => false, () => { }));
Reject(() => writer.Recover(reboot, _ => null, () => throw new IOException("Interrupted replacement")));
Reject(() => writer.Recover(boot, _ => null, () => { }));
writer.Recover(reboot, _ => null, () => { });
var next = writer.Begin(reboot);
Require(next != active, "Each launch gets independent ownership");
writer.Recover(reboot, id => id == next, () => { });
writer.Begin(new(0, -210));
Reject(() => writer.Recover(new(0, -220), _ => null, () => { }));
Reject(() => writer.Recover(new(190, 230), _ => null, () => { }));
writer.Recover(new(240, 250), _ => null, () => { });
Console.WriteLine("Profile writer recovery checks passed.");

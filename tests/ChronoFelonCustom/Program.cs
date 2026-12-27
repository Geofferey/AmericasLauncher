// SPDX-License-Identifier: GPL-2.0-only
// ChronoFelon built from source in a Custom Runner. A plain cargo build of it leaves a clockblocker.exe that looks
// installed but cannot start any game: its DLLs have other names and the 32-bit files are missing.
using AmericasLauncher.Models;
using AmericasLauncher.Services;

static void Check(bool condition, string reason)
{
    if (!condition) throw new Exception(reason);
}

static RunnerProfile Runner(string id, string url) => new() { Id = id, Name = id, GitUrl = url, Exe = @"target\release\victory.exe" };

var root = Directory.CreateTempSubdirectory("Launcher ChronoFelon ");
try
{
    RunnerService.CustomRunnersRoot = root.FullName;
    foreach (var url in new[] { "https://github.com/Geofferey/ChronoFelon", "https://github.com/someone/chronofelon.git" })
        Check(ChronoFelonService.IsCustomChronoFelon(Runner("custom2", url)), "Not recognised: " + url);
    Check(!ChronoFelonService.IsCustomChronoFelon(Runner("custom", "https://github.com/Geofferey/ChronoFelon-notes")), "Another repository was taken for ChronoFelon");
    Check(!ChronoFelonService.IsCustomChronoFelon(Runner("custom", "")), "An empty slot was taken for ChronoFelon");
    Check(!ChronoFelonService.IsCustomChronoFelon(Runner("vodka", "https://github.com/Geofferey/ChronoFelon")), "A built-in runner was taken for a Custom Runner");

    var profile = Runner("custom", "https://github.com/Geofferey/ChronoFelon");
    var source = RunnerService.SourceDir(profile);
    Check(source.StartsWith(root.FullName, StringComparison.OrdinalIgnoreCase), "The fixture is outside its folder");
    void Put(string path, string text)
    {
        path = Path.Combine(source, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    // What the launcher built before: one architecture, under Cargo's names.
    Put(@"target\release\clockblocker.exe", "old");
    Put(@"target\release\clockblocker_hook.dll", "old");
    Put(".al-exe.txt", @"target\release\clockblocker.exe");
    var runners = new RunnerService();
    Check(!runners.IsInstalled(profile), "A build without its DLLs counts as installed");

    foreach (var target in new[] { "x86_64-pc-windows-msvc", "i686-pc-windows-msvc" })
    {
        Check(ChronoFelonService.BuildCommands.Any(c => c.StartsWith("cargo ") && c.EndsWith("--target " + target)), "Not built: " + target);
        Put($@"target\{target}\release\clockblocker.exe", target + " exe");
        if (target.StartsWith("x86_64")) Put($@"target\{target}\release\clockblocker_hook.dll", target + " dll");
    }
    try
    {
        ChronoFelonService.GatherBuild(source);
        Check(false, "A missing 32-bit DLL was not reported");
    }
    catch (IOException) { }

    Put(@"target\i686-pc-windows-msvc\release\clockblocker_hook.dll", "i686-pc-windows-msvc dll");
    Put(".al-exe.txt", ChronoFelonService.GatherBuild(source));
    foreach (var (name, content) in new[]
             {
                 ("clockblocker.exe", "x86_64-pc-windows-msvc exe"), ("clockblocker_x64.dll", "x86_64-pc-windows-msvc dll"),
                 ("clockblocker-x86.exe", "i686-pc-windows-msvc exe"), ("clockblocker_x86.dll", "i686-pc-windows-msvc dll"),
             })
        Check(File.ReadAllText(Path.Combine(source, "dist", name)) == content, "Wrong file: " + name);
    Check(runners.IsInstalled(profile), "A complete build is not installed");

    // A game's settings as clockblocker's options. Saved games keep them, so the unit names must stay what it reads.
    var now = new DateTime(2024, 3, 31, 12, 30, 0);
    var game = new GameEntry();
    Check(ChronoFelonService.DateSeen(game, now) == null, "A game without settings has a date");
    game.RunAsDate = "2019-01-01T00:00:00";
    Check(ChronoFelonService.DateArguments(game) == "--date 2019-01-01T00:00:00" && !ChronoFelonService.NeedsNewerThanFirst(game),
        "A plain date no longer works with the first ChronoFelon");
    game.RunAsDateRelative = true;
    game.RunAsDateOffset = -1;
    game.RunAsDateUnit = "months";
    game.RunAsDateFixed = game.RunAsDateLate = game.RunAsAdmin = true;
    game.RunAsDateReturnAfter = 10;
    Check(ChronoFelonService.DateSeen(game, now) == new DateTime(2024, 2, 29, 12, 30, 0), "Wrong relative date");
    Check(ChronoFelonService.DateArguments(game) == "--offset -1months --fixed --return-after 10 --late --admin", "Wrong options: " + ChronoFelonService.DateArguments(game));
    Check(ChronoFelonService.NeedsNewerThanFirst(game), "The first ChronoFelon would ignore these settings silently");
    game.RunAsDateUnit = "years";
    game.RunAsDateOffset = -2000;
    Check(ChronoFelonService.DateSeen(game, now) == null, "A date before Windows' clock was accepted");
    Console.WriteLine("ChronoFelon in a Custom Runner: passed.");
}
finally { root.Delete(true); }

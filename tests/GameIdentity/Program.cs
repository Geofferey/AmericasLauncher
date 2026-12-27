// SPDX-License-Identifier: GPL-2.0-only
using AmericasLauncher.Models;
using AmericasLauncher.Services;

var root = Path.Combine(Path.GetTempPath(), "AmericasLauncher-GameIdentity-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var failures = 0;

try
{
    // 1. A GDK game: MicrosoftGame.Config beside the exe gives every value, in the order the manifest has them.
    var gdk = Game("Sample Racer", "game", "racer_master.exe");
    File.WriteAllText(Path.Combine(Path.GetDirectoryName(gdk)!, "MicrosoftGame.Config"), """
        <?xml version="1.0" encoding="utf-8"?>
        <Game configVersion="1">
          <Identity Name="SampleStudio.SampleRacer" Publisher="CN=0000" Version="2.4.0.1"/>
          <ExecutableList><Executable Name="racer_master.exe" TargetDeviceFamily="Scarlett" Id="Game"/></ExecutableList>
          <ShellVisuals DefaultDisplayName="Sample Racer Deluxe" PublisherDisplayName="Sample Studio"
                        Square150x150Logo="missing_150.png" Square44x44Logo="logo_44.png" SplashScreenImage="C:\Windows\splash.png"/>
        </Game>
        """);
    File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(gdk)!, "logo_44.png"), []);
    var info = GameIdentity.Detect(gdk);
    // Art: the first named image that is there; a rooted name is not followed out of the game.
    Check(info.Logo == Path.Combine(Path.GetDirectoryName(gdk)!, "logo_44.png"), $"GDK logo: '{info.Logo}'");
    Check(info.Splash == "", $"rooted splash refused: '{info.Splash}'");
    Check(info.Name == "Sample Racer Deluxe" && info.NameSource == GameIdentity.FromGameConfig, $"GDK name: {info}");
    Check(info.Publisher == "Sample Studio" && info.Version == "2.4.0.1" && info.StoreId == "SampleStudio.SampleRacer",
        $"GDK publisher, version, store ID: {info}");
    Check(info.Executables.SequenceEqual(["racer_master.exe"]), $"GDK executables: {string.Join(",", info.Executables)}");

    // 2. A namespaced appxmanifest.xml one folder up, with no MicrosoftGame.Config.
    var appx = Game("Sample Farm", "bin", "farm.exe");
    File.WriteAllText(Path.Combine(root, "Sample Farm", "appxmanifest.xml"), """
        <?xml version="1.0" encoding="utf-8"?>
        <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                 xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10">
          <Identity Name="SampleFarm.Game" Publisher="CN=1111" Version="1.2.3.0"/>
          <Properties><DisplayName>Sample Farm Story</DisplayName><PublisherDisplayName>Farm Folk</PublisherDisplayName></Properties>
          <Applications><Application Id="App" Executable="bin\farm.exe"><uap:VisualElements DisplayName="Farm">
            <uap:SplashScreen Image="art\splash.png"/></uap:VisualElements></Application></Applications>
        </Package>
        """);
    Directory.CreateDirectory(Path.Combine(root, "Sample Farm", "art"));
    File.WriteAllBytes(Path.Combine(root, "Sample Farm", "art", "splash.png"), []);
    info = GameIdentity.Detect(appx);
    Check(info.Splash == Path.Combine(root, "Sample Farm", "art", "splash.png"), $"appx splash beside its manifest: '{info.Splash}'");
    Check(info.Name == "Sample Farm Story" && info.NameSource == GameIdentity.FromAppxManifest, $"appx name: {info}");
    Check(info.Publisher == "Farm Folk" && info.Version == "1.2.3.0", $"appx publisher and version: {info}");

    // 3. A resource reference is not a name: the next source gives it (here the folder, past "bin" and "x64").
    var resource = Game("Sample Caves", Path.Combine("bin", "x64"), "caves.exe");
    File.WriteAllText(Path.Combine(Path.GetDirectoryName(resource)!, "MicrosoftGame.Config"), """
        <Game><Identity Name="SampleCaves" Version="0.9"/><ShellVisuals DefaultDisplayName="ms-resource:AppName"/></Game>
        """);
    info = GameIdentity.Detect(resource);
    Check(info.Name == "Sample Caves" && info.NameSource == GameIdentity.FromFolder, $"ms-resource skipped: {info}");
    Check(info.Version == "0.9", $"version still read from the manifest: {info}");

    // 4. A broken manifest and a DTD are not read, and do not stop detection.
    var broken = Game("Sample Broken", "", "broken.exe");
    File.WriteAllText(Path.Combine(Path.GetDirectoryName(broken)!, "MicrosoftGame.Config"), "<Game><ShellVisuals");
    File.WriteAllText(Path.Combine(Path.GetDirectoryName(broken)!, "appxmanifest.xml"), """
        <?xml version="1.0"?>
        <!DOCTYPE Package [<!ENTITY e "Entity Name">]>
        <Package><Properties><DisplayName>&e;</DisplayName></Properties></Package>
        """);
    info = GameIdentity.Detect(broken);
    Check(info.Name == "Sample Broken" && info.NameSource == GameIdentity.FromFolder, $"broken manifests ignored: {info}");

    // 5. An exe with version info: the launcher's own build output carries a product name.
    var own = typeof(GameIdentity).Assembly.Location;
    var ownExe = Path.ChangeExtension(own, ".exe");
    info = GameIdentity.Detect(File.Exists(ownExe) ? ownExe : own);
    Check(info.NameSource == GameIdentity.FromVersionInfo && info.Name.Length > 0, $"version info: {info}");

    // 6. Nothing but plain folders: the exe's own name.
    var plain = Path.Combine(Path.GetPathRoot(root)!, "bin", "nothing.exe");
    info = GameIdentity.Detect(plain);
    Check(info.Name == "nothing" && info.NameSource == GameIdentity.FromExeName, $"exe name: {info}");

    // 6b. Steam: a game in a second library (listed with escaped backslashes) is named from its appmanifest, and its
    // library art is the splash. Art in the current cache layout (librarycache\<appid>\) and the older flat one.
    var steamRoot = Path.Combine(root, "Steam");
    var library2 = Path.Combine(root, "SteamLibrary2");
    Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps"));
    Directory.CreateDirectory(Path.Combine(library2, "steamapps"));
    File.WriteAllText(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"),
        "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"" + steamRoot.Replace(@"\", @"\\") + "\"\n\t}\n" +
        "\t\"1\"\n\t{\n\t\t\"path\"\t\t\"" + library2.Replace(@"\", @"\\") + "\"\n\t}\n}\n");
    File.WriteAllText(Path.Combine(library2, "steamapps", "appmanifest_4242.acf"),
        "\"AppState\"\n{\n\t\"appid\"\t\t\"4242\"\n\t\"name\"\t\t\"Sample \\\"Quoted\\\" Raceway\"\n\t\"installdir\"\t\t\"SampleRaceway\"\n}\n");
    var steamExe = Path.Combine(library2, "steamapps", "common", "SampleRaceway", "bin", "raceway.exe");
    Directory.CreateDirectory(Path.GetDirectoryName(steamExe)!);
    File.WriteAllBytes(steamExe, []);
    var cache = Path.Combine(steamRoot, "appcache", "librarycache");
    Directory.CreateDirectory(Path.Combine(cache, "4242"));
    File.WriteAllBytes(Path.Combine(cache, "4242", "library_hero.jpg"), []);
    info = GameIdentity.Detect(steamExe, steamRoot: steamRoot);
    Check(info.Name == "Sample \"Quoted\" Raceway" && info.NameSource == GameIdentity.FromSteam, $"Steam name: {info}");
    Check(info.Splash == Path.Combine(cache, "4242", "library_hero.jpg"), $"Steam hero: '{info.Splash}'");
    File.Delete(Path.Combine(cache, "4242", "library_hero.jpg"));
    File.WriteAllBytes(Path.Combine(cache, "4242_header.jpg"), []);
    info = GameIdentity.Detect(steamExe, steamRoot: steamRoot);
    Check(info.Splash == Path.Combine(cache, "4242_header.jpg"), $"older flat cache, header when no hero: '{info.Splash}'");
    // Newer Steam: one folder per picture, named by its hash.
    Directory.CreateDirectory(Path.Combine(cache, "4242", "0a1b2c"));
    File.WriteAllBytes(Path.Combine(cache, "4242", "0a1b2c", "library_hero.jpg"), []);
    info = GameIdentity.Detect(steamExe, steamRoot: steamRoot);
    Check(info.Splash == Path.Combine(cache, "4242", "0a1b2c", "library_hero.jpg"), $"hero in a hash folder: '{info.Splash}'");
    Directory.Delete(Path.Combine(cache, "4242", "0a1b2c"), recursive: true);
    // A game's own manifest still names it first; Steam only adds what is missing.
    File.WriteAllText(Path.Combine(Path.GetDirectoryName(steamExe)!, "MicrosoftGame.Config"),
        "<Game><ShellVisuals DefaultDisplayName=\"Sample Raceway GDK\"/></Game>");
    info = GameIdentity.Detect(steamExe, steamRoot: steamRoot);
    Check(info.Name == "Sample Raceway GDK" && info.Splash == Path.Combine(cache, "4242_header.jpg"), $"manifest first, Steam art kept: {info}");
    // Outside every library, or with no Steam at all: no Steam match.
    Check(SteamLibrary.Find(gdk, steamRoot) == null, "an exe outside Steam's libraries");
    Check(SteamLibrary.Find(steamExe, Path.Combine(root, "NoSteam")) == null, "no Steam folder");

    // 6c. A shortcut gives a game what it starts with and the icon it shows (Add game reads it with ReadLink):
    // written with the launcher's own CreateLink, read back with the icon's variables expanded.
    var lnk = Path.Combine(root, "Sample Raceway.lnk");
    var workDir = Path.GetDirectoryName(steamExe)!;
    ShortcutService.CreateLink(lnk, steamExe, "-windowed -lang en", workDir, @"%SystemRoot%\System32\shell32.dll", "Sample", minimized: false, iconIndex: 3);
    var read = ShortcutService.ReadLink(lnk);
    Check(read != null && read.Target.Equals(steamExe, StringComparison.OrdinalIgnoreCase) && read.Arguments == "-windowed -lang en"
        && read.WorkingDir.Equals(workDir, StringComparison.OrdinalIgnoreCase), $"shortcut target, arguments, start in: {read}");
    Check(read != null && read.IconIndex == 3
        && read.IconPath.Equals(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "shell32.dll"), StringComparison.OrdinalIgnoreCase),
        $"shortcut icon, variables expanded: {read}");
    File.WriteAllText(Path.Combine(root, "not-a-link.lnk"), "text");
    Check(ShortcutService.ReadLink(Path.Combine(root, "not-a-link.lnk")) == null, "a file that is not a shortcut");

    // 6d. The game behind a shortcut that starts something else: its icon's exe, else an exe its arguments name, in the
    // target's or Start in folder. Without this, a game added from such a shortcut would be its launcher.
    var wrapped = Path.Combine(root, "Sample Wrapped");
    Directory.CreateDirectory(wrapped);
    var realGame = Path.Combine(wrapped, "SampleGame.exe");
    var launcherExe = Path.Combine(wrapped, "Launcher.exe");
    var outside = Path.Combine(root, "Other.exe");
    foreach (var f in new[] { realGame, launcherExe, outside }) File.WriteAllBytes(f, []);
    ShortcutService.LinkInfo Link(string args, string icon) => new(launcherExe, args, wrapped, icon, 0);
    Check(ShortcutGame.RealGame(Link("", realGame)) == realGame, "the icon's exe is the game");
    Check(ShortcutGame.RealGame(Link($"/immediate /startin \"{wrapped}\" 01\\01\\2019 00:00:00 \"{realGame}\"", launcherExe)) == realGame,
        "the exe the arguments name, quoted");
    Check(ShortcutGame.RealGame(Link("-run SampleGame.exe -windowed", "")) == realGame, "an unquoted, relative exe in the arguments");
    Check(ShortcutGame.RealGame(Link("", @"C:\Windows\System32\shell32.dll")) == null, "a system icon is not the game");
    Check(ShortcutGame.RealGame(Link($"\"{outside}\"", outside)) == null, "an exe outside the game's folder is not the game");
    Check(ShortcutGame.RealGame(new ShortcutService.LinkInfo(realGame, "", wrapped, realGame, 0)) == null, "a shortcut that starts the game itself");

    // 7. The configured game becomes the first entry once, with no runner, and is kept as it is after that.
    var config = new AppConfig { GameFolder = Path.GetDirectoryName(gdk)!, GameExe = gdk };
    Check(GameList.AddConfiguredGame(config), "configured game added");
    var entry = config.Games.Single();
    Check(entry.Name == "Sample Racer Deluxe" && entry.Exe == gdk && entry.Folder == config.GameFolder
        && entry.RunnerId == "" && !entry.NameSetByPlayer && entry.Id.Length == 32, "first entry");
    entry.Name = "My Racer";
    entry.NameSetByPlayer = true;
    entry.RunnerId = "vodka";
    config.GameExe = appx;
    Check(!GameList.AddConfiguredGame(config) && config.Games.Single() == entry && entry.Name == "My Racer",
        "a list with a game is left alone");

    // The welcome setup: nothing is added while it is still to do, so a restart cannot add the game without its runner.
    // When it ends, the game is the first entry, with the runner chosen there.
    var fresh = new AppConfig { GameFolder = Path.GetDirectoryName(gdk)!, GameExe = gdk, WelcomeSetupDone = false };
    Check(!GameList.AddConfiguredGame(fresh) && fresh.Games.Count == 0, "no entry before the welcome setup ends");
    fresh.WelcomeSetupDone = true;
    Check(GameList.AddConfiguredGame(fresh, "vodka") && fresh.Games.Single() is { RunnerId: "vodka", Name: "Sample Racer Deluxe" } first
        && first.Exe == gdk && first.Folder == fresh.GameFolder, "the welcome setup's game and runner are the first entry");

    // 8. No exe set: nothing is added.
    Check(!GameList.AddConfiguredGame(new AppConfig { GameFolder = root }), "no exe, no entry");

    // 9. The list survives a save and a load; settings without it load an empty list.
    var path = Path.Combine(root, "config.json");
    ConfigService.SaveOrThrow(path, config);
    var loaded = ConfigService.Load(path, out _);
    Check(loaded.Games.Count == 1 && loaded.Games[0].Id == entry.Id && loaded.Games[0].RunnerId == "vodka"
        && loaded.Games[0].NameSetByPlayer, "list saved and loaded");
    File.WriteAllText(path, """{"GameExe":"C:\\x.exe"}""");
    Check(ConfigService.Load(path, out _).Games.Count == 0, "older settings load an empty list");
}
finally
{
    try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
}

if (failures > 0)
{
    Console.Error.WriteLine($"{failures} game identity check(s) failed.");
    return 1;
}
Console.WriteLine("Game identity and game list checks passed.");
return 0;

string Game(string name, string sub, string exe)
{
    var dir = Path.Combine(root, name, sub);
    Directory.CreateDirectory(dir);
    var path = Path.Combine(dir, exe);
    File.WriteAllBytes(path, []);
    return path;
}

void Check(bool ok, string message)
{
    if (ok) return;
    failures++;
    Console.Error.WriteLine("FAIL: " + message);
}

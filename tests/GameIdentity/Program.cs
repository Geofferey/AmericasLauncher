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

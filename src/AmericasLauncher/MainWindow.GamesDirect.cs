// SPDX-License-Identifier: GPL-2.0-only
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// Launch Games: a game that starts directly, with no runner (GameEntry.DirectRunnerId). Its own exe starts in its own
/// folder with the command line saved with the game. It is tracked like a runner's game: the running screen, Stop and
/// play time follow it (MainWindow.PlayTime.cs, MainWindow.Session.cs), and no other game starts while it runs.
/// Settings > Game Folder and Game Executable stay as they are: they belong to the runners.
/// </summary>
public partial class MainWindow
{
    private const string DirectKeyPrefix = "game:";
    private readonly Dictionary<string, DirectRun> _directGames = new(StringComparer.OrdinalIgnoreCase);
    private Action<ImageSource>? _directKeyArt;

    /// <summary>The key of a direct game's play time, log and running screen.</summary>
    private static string DirectGameKey(GameEntry game) => DirectKeyPrefix + game.Id;

    private bool IsDirectGameKey(string key) => _directGames.ContainsKey(key);

    /// <summary>
    /// The game folder of a running game (the running screen's Game folder): a game started directly has its own;
    /// a runner's game is the one Launch Games handed to the runners.
    /// </summary>
    private string SessionGameFolder(string key) =>
        key.StartsWith(DirectKeyPrefix, StringComparison.Ordinal)
        && _config.Games.FirstOrDefault(g => DirectGameKey(g) == key) is { } game
            ? game.Folder : _config.GameFolder;

    /// <summary>The runner page with the games list, and this game's own banner in place of a runner's card.</summary>
    private void ShowDirectGame(GameEntry game)
    {
        ShowGameWithoutRunner(game.Name, "");
        GameNoRunnerCard.Visibility = Visibility.Collapsed;
        GameDirectPanel.Visibility = Visibility.Visible;

        var info = GameIdentity.Detect(game.Exe, game.Folder);
        GameDirectName.Text = game.Name;
        GameDirectPublisher.Text = info.Publisher;
        var filesThere = GamePaths.GameExeExists(game.Exe);
        GameDirectInfo.Text = !filesThere ? "The game's files are not there any more."
            : info.Version.Length > 0 ? "Version " + info.Version : "";
        GameDirectInfo.Visibility = GameDirectInfo.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        GameArgsBox.Text = game.Arguments;
        ShowDirectLauncher(game);
        ShowDirectOptionsNote(game);
        ShowRunAsDate(game);
        GameDirectLaunchButton.IsEnabled = filesThere;
        ShowDirectArt(info);
        FillDirectLocationBar(game);
        UpdateDirectGameState(game);
    }

    /// <summary>The game's own picture, at the banner's right as on the runner cards; else the runners' cover.</summary>
    private void ShowDirectArt(GameInfo info)
    {
        if (((ImageSource?)LoadGameImage(info.Splash) ?? _keyArtCover) is not { } picture) return;
        if (_directKeyArt == null) _directKeyArt = AddKeyArt(GameDirectBanner, GameDirectText, picture);
        else _directKeyArt(picture);
    }

    /// <summary>The pill and the button: running (Stop Game) or ready (Launch Game).</summary>
    private void UpdateDirectGameState(GameEntry game)
    {
        var running = _directGames.ContainsKey(DirectGameKey(game));
        GameDirectStatus.Text = running ? "Running" : "Starts directly, without a runner";
        GameDirectDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, running ? "Status.Success" : "Text.StatusIdle");
        GameDirectLaunchButton.Content = running ? "Stop Game" : "Launch Game";
        if (Localizer.Translating) Localizer.Apply(GameDirectPanel);
    }

    private void GameArgsBox_LostFocus(object sender, RoutedEventArgs e) => SaveDirectArguments();

    /// <summary>The options header says what starts the game and with what, so it can stay folded.</summary>
    private void ShowDirectOptionsNote(GameEntry game)
    {
        var launcher = game.LauncherExe.Length > 0 ? Path.GetFileName(game.LauncherExe) : "";
        var parts = new[] { launcher, game.Arguments }.Where(p => p.Length > 0).ToArray();
        GameOptionsNote.Text = parts.Length > 0
            ? Localizer.T("Starts with:") + " " + string.Join(" ", parts)
            : Localizer.T("Arguments the game's .exe gets when it starts, saved with this game.");
    }

    /// <summary>The Run as date card: shown only for Chrono Felon, with the date, or an Install button when it is not downloaded.</summary>
    private void ShowRunAsDate(GameEntry game)
    {
        GameDateCard.Visibility = game.IsChronoFelon ? Visibility.Visible : Visibility.Collapsed;
        if (!game.IsChronoFelon) return;
        var installed = ChronoFelonService.InstalledExe(_config.ChronoFelonTag) != null;
        GameDateReady.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        GameDateInstall.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
        GameDateBox.Text = game.RunAsDate;
        GameDateFixed.IsChecked = game.RunAsDateFixed;
        ShowDateStatus(game);
    }

    private void ShowDateStatus(GameEntry game)
    {
        if (game.RunAsDate.Length == 0)
            GameDateStatus.Text = Localizer.T("Set a date, for example 2019-01-01.");
        else if (Services.GameDate.Parse(game.RunAsDate) is { } date)
            GameDateStatus.Text = Localizer.T("The game will see") + " " + date.ToString("f")
                + (game.RunAsDateFixed ? ", " + Localizer.T("kept there.") : ", " + Localizer.T("then the clock runs on."));
        else
            GameDateStatus.Text = Localizer.T("That is not a date. Use 2019-01-01, or 2019-01-01T08:00:00.");
    }

    private void GameDateBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { IsChronoFelon: true } game) return;
        var text = GameDateBox.Text.Trim();
        // Keep the canonical form when it parses, so clockblocker gets a shape it reads.
        if (Services.GameDate.Parse(text) is { } date) text = Services.GameDate.Format(date);
        if (text == game.RunAsDate) { ShowDateStatus(game); return; }
        game.RunAsDate = text;
        _configService.Save(_config);
        GameDateBox.Text = text;
        ShowDateStatus(game);
    }

    private void GameDateFixed_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { IsChronoFelon: true } game) return;
        game.RunAsDateFixed = GameDateFixed.IsChecked == true;
        _configService.Save(_config);
        ShowDateStatus(game);
    }

    private async void GameChronoInstall_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { IsChronoFelon: true } game) return;
        var button = (System.Windows.Controls.Button)sender;
        button.IsEnabled = false;
        GameDateInstallText.Text = Localizer.T("Downloading Chrono Felon...");
        var log = _runnerLogs.Get(DirectGameKey(game));
        try
        {
            var release = await ChronoFelonService.FetchLatestAsync();
            if (release.SumsUrl == null)
            {
                var answer = LocBox.Show("This Chrono Felon release has no SHA-256 list, so the download cannot be checked. Download it anyway?",
                    GamesCaption, MessageBoxButton.OKCancel, MessageBoxImage.Warning);
                if (answer != MessageBoxResult.OK) { ResetChronoInstall(button); return; }
            }
            await ChronoFelonService.PrepareAsync(release, allowUnverified: true);
            _config.ChronoFelonTag = release.Tag;
            _configService.Save(_config);
            log.Write($"Chrono Felon {release.Tag} downloaded.");
        }
        catch (Exception ex)
        {
            log.Write("[!!] Chrono Felon download: " + ex.Message);
            LocBox.Show(ex.Message, GamesCaption, MessageBoxButton.OK, MessageBoxImage.Warning);
            ResetChronoInstall(button);
            return;
        }
        if (SelectedGame == game) ShowRunAsDate(game);
    }

    private static void ResetChronoInstall(System.Windows.Controls.Button button)
    {
        button.IsEnabled = true;
        button.Content = Localizer.T("Install Chrono Felon");
    }

    private void ShowDirectLauncher(GameEntry game)
    {
        var set = game.LauncherExe.Length > 0;
        GameLauncherChip.Text = game.LauncherExe;
        GameLauncherChip.Visibility = set ? Visibility.Visible : Visibility.Collapsed;
        GameLauncherNone.Visibility = set ? Visibility.Collapsed : Visibility.Visible;
        GameLauncherClearButton.IsEnabled = set;
    }

    private void GameLauncherChoose_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { StartsDirectly: true } game) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = Localizer.T("Select the program that starts the game"),
            Filter = Localizer.T("Program (*.exe)") + "|*.exe",
            InitialDirectory = Directory.Exists(game.Folder) ? game.Folder : "",
        };
        if (dlg.ShowDialog(this) != true || !GamePaths.GameExeExists(dlg.FileName)) return;
        if (string.Equals(dlg.FileName, game.Exe, StringComparison.OrdinalIgnoreCase))
        {
            LocBox.Show("That is the game's own .exe. Choose the program that starts it, or leave Launcher empty.", GamesCaption,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        SetDirectLauncher(game, dlg.FileName);
    }

    private void GameLauncherClear_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is { StartsDirectly: true } game) SetDirectLauncher(game, "");
    }

    private void SetDirectLauncher(GameEntry game, string launcher)
    {
        if (game.LauncherExe == launcher) return;
        game.LauncherExe = launcher;
        _configService.Save(_config);
        ShowDirectLauncher(game);
        ShowDirectOptionsNote(game);
    }

    private void SaveDirectArguments()
    {
        if (SelectedGame is not { StartsDirectly: true } game) return;
        var args = GameArgsBox.Text.Trim();
        if (args == game.Arguments) return;
        game.Arguments = args;
        _configService.Save(_config);
        ShowDirectOptionsNote(game);
    }

    private async void GameDirectLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { StartsDirectly: true } game) return;
        var key = DirectGameKey(game);
        if (_directGames.ContainsKey(key))
        {
            await StopDirectGameAsync(key);
            return;
        }
        SaveDirectArguments();
        StartDirectGame(game, fromShortcut: false);
    }

    /// <summary>
    /// Starts a game that starts directly: from its Launch Game, or from a shortcut (--play game:&lt;id&gt;, whose
    /// close-on-start and exit-on-close then apply, MainWindow.CommandLine.cs). False when it did not start.
    /// </summary>
    private bool StartDirectGame(GameEntry game, bool fromShortcut)
    {
        var key = DirectGameKey(game);
        void Problem(string message)
        {
            if (fromShortcut) CommandLineProblem(message);
            else LocBox.Show(message, GamesCaption, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        if (BlockedByRunningGame()) return false;   // one game at a time, as for the runners
        if (!GamePaths.GameExeExists(game.Exe))
        {
            Problem($"The files of {game.Name} are not there any more: {game.Exe}");
            return false;
        }
        // The game's launcher when it has one (it starts the game), else the game's own exe.
        var inner = DirectStartExe(game);
        if (inner == null)
        {
            Problem($"The launcher of {game.Name} is not there any more: {game.LauncherExe}. Choose it again, or clear it, on Launch Games.");
            return false;
        }
        // Chrono Felon starts the game through clockblocker.exe, which sets its clock to the chosen date.
        var (start, arguments) = ChronoFelonStart(game, inner, game.Arguments);
        if (start == null)
        {
            Problem(arguments);   // why Chrono Felon cannot start it
            return false;
        }

        var log = _runnerLogs.Get(key);
        Process? process;
        try
        {
            process = Process.Start(new ProcessStartInfo(start, arguments)
            {
                // A shortcut's Start in folder when it had one, else the folder of what starts.
                WorkingDirectory = Directory.Exists(game.WorkingFolder) ? game.WorkingFolder : Path.GetDirectoryName(inner) ?? game.Folder,
                UseShellExecute = false,
            });
        }
        catch (Win32Exception ex)
        {
            // 740: the program asks to run as administrator, which a plain start cannot give it.
            var message = ex.NativeErrorCode == 740
                ? $"{game.Name} asks to run as administrator, so it cannot be started from here."
                : $"{game.Name} could not be started: {ex.Message}";
            log.Write("[!!] " + message);
            Problem(message);
            return false;
        }
        if (process == null) return false;

        log.Write($"Started {start}" + (arguments.Length > 0 ? " " + arguments : "") + ".");
        var run = new DirectRun(game, process, start);
        _directGames[key] = run;
        PlayTimeStart(key, game.Name);
        if (SelectedGame == game && GameDirectPanel.IsVisible) UpdateDirectGameState(game);
        run.Timer.Tick += (_, _) => WatchDirectGame(key, run);
        run.Timer.Start();
        if (fromShortcut)
        {
            _argGameStarted = true;
            CommandLineGameRunning();   // --close-on-start
        }
        return true;
    }

    /// <summary>A shortcut made for a game started directly: --play game:&lt;id&gt;.</summary>
    private void PlayGameFromCommandLine(string key)
    {
        if (_config.Games.FirstOrDefault(g => DirectGameKey(g) == key) is not { } game)
        {
            CommandLineProblem("This shortcut's game is no longer on Launch Games. Add it again, then make a new shortcut.");
            return;
        }
        if (!game.StartsDirectly)
        {
            CommandLineProblem($"{game.Name} now plays with a runner. Make a new shortcut on Launch Games.");
            return;
        }
        StartDirectGame(game, fromShortcut: true);
    }

    /// <summary>The exe that starts the game: its launcher when one is set (null when that is gone), else the game's own.</summary>
    private static string? DirectStartExe(GameEntry game) =>
        game.LauncherExe.Length == 0 ? game.Exe : GamePaths.GameExeExists(game.LauncherExe) ? game.LauncherExe : null;

    /// <summary>
    /// What actually starts a game started directly: for Chrono Felon, clockblocker.exe wrapping the inner start with
    /// the date; otherwise the inner start as it is. On failure the exe is null and the string is the reason.
    /// </summary>
    private (string? Exe, string Args) ChronoFelonStart(GameEntry game, string inner, string innerArgs)
    {
        if (!game.IsChronoFelon) return (inner, innerArgs);
        if (ChronoFelonService.InstalledExe(_config.ChronoFelonTag) is not { } clockblocker)
            return (null, $"Chrono Felon is not installed yet. Install it on {game.Name}'s page, then Launch Game.");
        if (Services.GameDate.Parse(game.RunAsDate) == null)
            return (null, $"Set the date for {game.Name} under Run as date first.");
        var args = $"--date {game.RunAsDate}" + (game.RunAsDateFixed ? " --fixed" : "") + $" -- \"{inner}\"" + (innerArgs.Length > 0 ? " " + innerArgs : "");
        return (clockblocker, args);
    }

    /// <summary>
    /// A game started directly, while it runs. What was started may be the game's launcher, which can end as soon as
    /// the game is up: the game's own exe is looked for by its path and followed too, and the run lasts while either runs.
    /// </summary>
    private sealed class DirectRun(GameEntry game, Process started, string startedExe)
    {
        public GameEntry Game { get; } = game;
        public Process Started { get; } = started;
        public bool ThroughLauncher { get; } = !string.Equals(startedExe, game.Exe, StringComparison.OrdinalIgnoreCase);
        public RunningProcess? GameProcess { get; set; }
        public int GamePid { get; set; }
        public DateTime? StartedEndedAt { get; set; }
        public System.Windows.Threading.DispatcherTimer Timer { get; } = new() { Interval = TimeSpan.FromSeconds(2) };
    }

    // A launcher may end before its game is up: the game has this long to appear.
    private static readonly TimeSpan GameAppearsWithin = TimeSpan.FromMinutes(1);

    private void WatchDirectGame(string key, DirectRun run)
    {
        if (!_directGames.TryGetValue(key, out var tracked) || tracked != run) { run.Timer.Stop(); return; }
        var log = _runnerLogs.Get(key);
        if (run.ThroughLauncher && run.GameProcess == null && FindRunningExe(run.Game.Exe) is var (found, pid))
        {
            (run.GameProcess, run.GamePid) = (found, pid);
            log.Write($"The game is running: {run.Game.Exe}.");
        }
        bool startedRuns;
        try { startedRuns = !run.Started.HasExited; }
        catch (InvalidOperationException) { startedRuns = false; }
        if (!startedRuns && run.StartedEndedAt == null)
        {
            run.StartedEndedAt = DateTime.UtcNow;
            if (run.ThroughLauncher) log.Write("The launcher has closed.");
        }
        var gameRuns = run.GameProcess is { HasExited: false };
        var waitingForGame = run.ThroughLauncher && run.GameProcess == null
            && run.StartedEndedAt is { } ended && DateTime.UtcNow - ended < GameAppearsWithin;
        if (startedRuns || gameRuns || waitingForGame) return;
        if (run.ThroughLauncher && run.GameProcess == null) log.Write("The game did not start within a minute of its launcher closing.");
        EndDirectRun(key, run);
    }

    /// <summary>A running process of that exe (by its full path), or null.</summary>
    private static (RunningProcess Process, int Pid)? FindRunningExe(string exe)
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
        {
            using (process)
            {
                if (RunningProcess.Open(process.Id) is not { } running) continue;
                if (string.Equals(running.Path, exe, StringComparison.OrdinalIgnoreCase)) return (running, process.Id);
                running.Dispose();
            }
        }
        return null;
    }

    private void EndDirectRun(string key, DirectRun run)
    {
        run.Timer.Stop();
        if (!_directGames.TryGetValue(key, out var tracked) || tracked != run) return;
        _directGames.Remove(key);
        var log = _runnerLogs.Get(key);
        log.Write("The game has closed.");
        if (PlayTimeStop(key) is { } played) log.Write(played);
        run.GameProcess?.Dispose();
        run.Started.Dispose();
        if (SelectedGame == run.Game && GameDirectPanel.IsVisible) UpdateDirectGameState(run.Game);
        CommandLineGameEnded();   // --exit-on-close, when a shortcut started it
    }

    /// <summary>
    /// Asks the game, then what started it, to close as their windows' close buttons do; ends whichever still runs after
    /// ten seconds. The run then ends at its next check.
    /// </summary>
    private async Task StopDirectGameAsync(string key)
    {
        if (!_directGames.TryGetValue(key, out var run)) return;
        var log = _runnerLogs.Get(key);
        log.Write("Stopping the game...");
        bool AskToClose(int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited && process.CloseMainWindow();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
        }
        bool StartedRuns()
        {
            try { return !run.Started.HasExited; }
            catch (InvalidOperationException) { return false; }
        }
        if (run.GameProcess is { HasExited: false }) AskToClose(run.GamePid);
        if (StartedRuns()) { try { run.Started.CloseMainWindow(); } catch (InvalidOperationException) { } }

        var until = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < until && (StartedRuns() || run.GameProcess is { HasExited: false })) await Task.Delay(500);
        try
        {
            if (run.GameProcess is { HasExited: false } game && !game.Terminate()) log.Write("[!!] Could not end the game.");
            if (StartedRuns()) run.Started.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            log.Write("[!!] Could not stop the game: " + ex.Message);
        }
    }

    /// <summary>As the runner pages' location bar: where the game is, with Open.</summary>
    private void FillDirectLocationBar(GameEntry game)
    {
        var glyph = new TextBlock { Text = "\uE8B7", FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icon");
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "Text.Secondary");
        var icon = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Child = glyph };
        icon.SetResourceReference(Border.BackgroundProperty, "Surface.Elevated");

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        text.Children.Add(Label(Localizer.T("Installed in"), 12, "Text.Tertiary"));
        text.Children.Add(new Controls.PathChip { Text = game.Folder, Margin = new Thickness(0, 4, 0, 0) });

        var open = new Button { Content = Localizer.T("Open"), Tag = "\uE838", Style = (Style)FindResource("DockButton"), VerticalAlignment = VerticalAlignment.Center };
        open.Click += (_, _) => Reveal(game.Folder);
        open.IsEnabled = Directory.Exists(game.Folder);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 1);
        Grid.SetColumn(open, 2);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        grid.Children.Add(open);
        GameDirectLocationBar.Child = grid;
    }
}

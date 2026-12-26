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
    private readonly Dictionary<string, Process> _directGames = new(StringComparer.OrdinalIgnoreCase);
    private Action<ImageSource>? _directKeyArt;

    /// <summary>The key of a direct game's play time, log and running screen.</summary>
    private static string DirectGameKey(GameEntry game) => DirectKeyPrefix + game.Id;

    private bool IsDirectGameKey(string key) => _directGames.ContainsKey(key);

    /// <summary>
    /// The game folder of a running game (the running screen's Game folder): a game started directly has its own;
    /// a runner's game is the one in Settings.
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
        ShowDirectOptionsNote(game);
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

    /// <summary>The options header says what the game starts with, so it can stay folded.</summary>
    private void ShowDirectOptionsNote(GameEntry game) =>
        GameOptionsNote.Text = game.Arguments.Length > 0
            ? Localizer.T("Starts with:") + " " + game.Arguments
            : Localizer.T("Arguments the game's .exe gets when it starts, saved with this game.");

    private void SaveDirectArguments()
    {
        if (SelectedGame is not { IsDirect: true } game) return;
        var args = GameArgsBox.Text.Trim();
        if (args == game.Arguments) return;
        game.Arguments = args;
        _configService.Save(_config);
        ShowDirectOptionsNote(game);
    }

    private async void GameDirectLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { IsDirect: true } game) return;
        var key = DirectGameKey(game);
        if (_directGames.ContainsKey(key))
        {
            await StopDirectGameAsync(key);
            return;
        }
        if (BlockedByRunningGame()) return;   // one game at a time, as for the runners
        SaveDirectArguments();
        if (!GamePaths.GameExeExists(game.Exe))
        {
            LocBox.Show($"The files of {game.Name} are not there any more: {game.Exe}", GamesCaption, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var log = _runnerLogs.Get(key);
        Process? process;
        try
        {
            var start = new ProcessStartInfo(game.Exe, game.Arguments)
            {
                // A shortcut's Start in folder when it had one, else the exe's own.
                WorkingDirectory = Directory.Exists(game.WorkingFolder) ? game.WorkingFolder : Path.GetDirectoryName(game.Exe) ?? game.Folder,
                UseShellExecute = false,
            };
            process = Process.Start(start);
        }
        catch (Win32Exception ex)
        {
            // 740: the game asks to run as administrator, which a plain start cannot give it.
            var message = ex.NativeErrorCode == 740
                ? $"{game.Name} asks to run as administrator, so it cannot be started from here."
                : $"{game.Name} could not be started: {ex.Message}";
            log.Write("[!!] " + message);
            LocBox.Show(message, GamesCaption, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (process == null) return;

        log.Write($"Started {game.Exe}" + (game.Arguments.Length > 0 ? " " + game.Arguments : "") + ".");
        _directGames[key] = process;
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => Dispatcher.BeginInvoke(() => DirectGameExited(key, game, process));
        PlayTimeStart(key, game.Name);
        UpdateDirectGameState(game);
        if (process.HasExited) DirectGameExited(key, game, process);   // it ended before Exited was wired
    }

    private void DirectGameExited(string key, GameEntry game, Process process)
    {
        if (!_directGames.TryGetValue(key, out var tracked) || tracked != process) return;
        _directGames.Remove(key);
        var code = 0;
        try { code = process.ExitCode; } catch (InvalidOperationException) { }
        var log = _runnerLogs.Get(key);
        log.Write(code == 0 ? "The game has closed." : $"The game has closed (exit code {code}).");
        if (PlayTimeStop(key) is { } played) log.Write(played);
        process.Dispose();
        if (SelectedGame == game && GameDirectPanel.IsVisible) UpdateDirectGameState(game);
    }

    /// <summary>Asks the game to close, as its window's close button does; ends it after ten seconds if it is still running.</summary>
    private async Task StopDirectGameAsync(string key)
    {
        if (!_directGames.TryGetValue(key, out var process)) return;
        var log = _runnerLogs.Get(key);
        try
        {
            if (process.HasExited) return;
            log.Write("Stopping the game...");
            if (process.CloseMainWindow())
            {
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try { await process.WaitForExitAsync(wait.Token); return; }
                catch (OperationCanceledException) { }
            }
            if (!process.HasExited) process.Kill(entireProcessTree: true);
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

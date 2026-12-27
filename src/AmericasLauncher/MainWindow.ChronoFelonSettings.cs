// SPDX-License-Identifier: GPL-2.0-only
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// ChronoFelon's Game Settings: the date one game sees and how it gets it, as RunAsDate has them. Saved with the game
/// (GameEntry.RunAsDate and the settings after it), so each game has its own. Opened from its banner on Launch Games.
/// </summary>
public partial class MainWindow
{
    private const int FirstGameYear = 1980, LastGameYear = 2100;

    // A Custom Runner's build started from a game's page: which runner, and what to say about it there.
    private (string RunnerId, string Text) _chronoBuild = ("", "");

    /// <summary>The banner's part for ChronoFelon: Game Settings, the date in words, and Install (or Build) until it is there.</summary>
    private void ShowChronoFelonGame(GameEntry game)
    {
        var chrono = UsesChronoFelon(game);
        var install = chrono && ChronoFelonExe(game) == null && !_directGames.ContainsKey(DirectGameKey(game));
        GameChronoSettingsButton.Visibility = GameDateStatus.Visibility = chrono ? Visibility.Visible : Visibility.Collapsed;
        GameChronoInstallButton.Visibility = install ? Visibility.Visible : Visibility.Collapsed;
        GameDirectLaunchButton.Visibility = install ? Visibility.Collapsed : Visibility.Visible;
        if (!chrono) return;
        var custom = !SameId(game.RunnerId, RunnerIds.ChronoFelon);
        GameChronoInstallButton.Content = Localizer.T(custom ? "Build ChronoFelon" : "Install ChronoFelon");
        GameChronoInstallButton.IsEnabled = custom ? !RunnerOperationInProgress : !_chronoBusy;
        var progress = custom ? SameId(_chronoBuild.RunnerId, game.RunnerId) ? _chronoBuild.Text : "" : _chronoStatus;
        GameDateStatus.Text = install
            ? progress.Length > 0 ? progress : Localizer.T(custom ? "ChronoFelon is not built yet." : "ChronoFelon is not installed yet.")
            : ChronoFelonService.DateSeen(game, DateTime.Now) != null ? GameDateInWords(game)
            : Localizer.T("No date is set yet. Choose one in Game Settings.");
    }

    /// <summary>An install can start on the runner's card or on a game's page: the game shown follows it either way.</summary>
    private void RefreshChronoFelonGame()
    {
        if (GameDirectPanel.IsVisible && SelectedGame is { } game && UsesChronoFelon(game)) ShowChronoFelonGame(game);
    }

    private async void GameChronoInstall_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } game) return;
        if (_runnerRegistry.FindProfile(game.RunnerId) is not { IsCustom: true } profile)
        {
            await ChronoFelonInstallAsync();
            return;
        }
        // As Build on its card: with Review Before Build the source is downloaded there first, to be read.
        if (RunnerOperationInProgress) return;
        if (RunnerService.LinkedExe(profile) != null)
        {
            _chronoBuild = (profile.Id, "Your copy of ChronoFelon has files missing. Its four files belong in one folder.");
            RefreshChronoFelonGame();
            return;
        }
        if (_config.ReviewBeforeBuild && !RunnerService.HasSource(profile))
        {
            _chronoBuild = (profile.Id, $"Open {profile.DisplayName} on Other Runners and use Update Source first.");
            RefreshChronoFelonGame();
            return;
        }
        _chronoBuild = (profile.Id, "Building ChronoFelon...");
        var build = BuildRunnerAsync(profile);
        RefreshChronoFelonGame();
        _chronoBuild = (profile.Id, await build ? "" : $"The build did not finish. Its messages are on Other Runners, under {profile.DisplayName}.");
        RefreshChronoFelonGame();
    }

    /// <summary>What the game's settings do, in a sentence. The game must have a date.</summary>
    private static string GameDateInWords(GameEntry game)
    {
        var date = ChronoFelonService.DateSeen(game, DateTime.Now) ?? DateTime.Now;
        return Localizer.T("The game will see") + " " + date.ToString("f") + ", "
            + Localizer.T(game.RunAsDateFixed ? "kept there." : "then the clock runs on.")
            + (game.RunAsDateReturnAfter > 0 ? $" After {game.RunAsDateReturnAfter} seconds it sees the real date again." : "");
    }

    /// <summary>Why this clockblocker.exe cannot give the game its date, or null when it can.</summary>
    private static string? ChronoFelonProblem(GameEntry game, string clockblocker) =>
        ChronoFelonService.DateSeen(game, DateTime.Now) == null ? $"Set the date for {game.Name} in its Game Settings first."
        : ChronoFelonService.NeedsNewerThanFirst(game) && !ChronoFelonService.IsNewerThanFirst(clockblocker)
            ? $"The ChronoFelon you have is too old for the settings of {game.Name}. Update it on its card. An older one only sets a fixed date."
        : null;

    private static string ChronoFelonError(string errors, int exitCode)
    {
        var text = errors.Trim();
        if (text.StartsWith("clockblocker: ", StringComparison.Ordinal)) text = text["clockblocker: ".Length..];
        return text.Length == 0 ? $"It ended with code {exitCode}." : text.Replace("use --admin", "turn on Run as administrator in its Game Settings");
    }

    /// <summary>clockblocker.exe ended without starting the game: says why.</summary>
    private async Task ChronoFelonFailedAsync(string key, DirectRun run)
    {
        run.Timer.Stop();
        var exitCode = run.Started.ExitCode;
        var message = $"ChronoFelon could not start {run.Game.Name}: {ChronoFelonError(await run.ChronoErrors!, exitCode)}";
        _runnerLogs.Get(key).Write("[!!] " + message);
        run.Problem?.Invoke(message);
        EndDirectRun(key, run);
    }

    /// <summary>
    /// Gives the date to the game while it already runs, started outside the launcher. It is then followed as if it had
    /// been started here.
    /// </summary>
    private async Task AttachChronoFelonAsync(GameEntry game)
    {
        var key = DirectGameKey(game);
        void Problem(string message) => LocBox.Show(message, GamesCaption, MessageBoxButton.OK, MessageBoxImage.Warning);
        if (_directGames.ContainsKey(key))
        {
            Problem($"{game.Name} was started here, so it already has its date. A change applies the next time it starts.");
            return;
        }
        if (BlockedByRunningGame()) return;
        if (ChronoFelonExe(game) is not { } clockblocker)
        {
            Problem("ChronoFelon is not installed yet.");
            return;
        }
        if (!ChronoFelonService.IsNewerThanFirst(clockblocker))
        {
            Problem("The ChronoFelon you have is too old to attach to a running game. Update it on its card.");
            return;
        }
        if (FindRunningExe(game.Exe) is not var (found, pid))
        {
            Problem($"{game.Name} is not running. Start it first, then attach.");
            return;
        }
        var log = _runnerLogs.Get(key);
        Process? process = null;
        try
        {
            var arguments = $"{ChronoFelonService.DateArguments(game)} --attach {pid}";
            process = Process.Start(new ProcessStartInfo(clockblocker, arguments)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            })!;
            log.Write($"Started {clockblocker} {arguments}.");
            var errors = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
            {
                var message = $"The date could not be given to {game.Name}: {ChronoFelonError(errors, process.ExitCode)}";
                log.Write("[!!] " + message);
                Problem(message);
                return;
            }
            log.Write("ChronoFelon has set the game's date.");
            if (_directGames.ContainsKey(key) || _sessions.Count > 0) return;   // something else started meanwhile
            TrackDirectGame(key, new DirectRun(game, process, clockblocker)
            {
                GameProcess = found, GamePid = pid, StartedEndedAt = DateTime.UtcNow,
            });
            (found, process) = (null!, null);   // the run's now
        }
        catch (Win32Exception ex) { Problem("ChronoFelon could not be started: " + ex.Message); }
        finally
        {
            found?.Dispose();
            process?.Dispose();
        }
    }

    private void GameChronoSettings_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is { } game && UsesChronoFelon(game)) OpenChronoFelonSettings(game);
    }

    private void OpenChronoFelonSettings(GameEntry game)
    {
        // Without a date yet, today is the start to choose from. Nothing is saved before Save.
        var start = GameDate.Parse(game.RunAsDate) ?? DateTime.Today;

        ComboBox Box(string name, IEnumerable<string> items, int selected)
        {
            var box = new ComboBox { Style = (Style)FindResource("ModernComboBox"), ItemsSource = items.ToArray(), SelectedIndex = selected };
            System.Windows.Automation.AutomationProperties.SetName(box, Localizer.T(name));
            return box;
        }
        static IEnumerable<string> Numbers(int from, int to) =>
            Enumerable.Range(from, to - from + 1).Select(n => n.ToString("00", CultureInfo.InvariantCulture));

        // A date typed by hand before may lie outside the usual years: the list then reaches it.
        var firstYear = Math.Min(FirstGameYear, start.Year);
        var year = Box("Year", Numbers(firstYear, Math.Max(LastGameYear, start.Year)), start.Year - firstYear);
        var month = Box("Month", CultureInfo.CurrentCulture.DateTimeFormat.MonthNames.Take(12), start.Month - 1);
        var day = Box("Day", Numbers(1, DateTime.DaysInMonth(start.Year, start.Month)), start.Day - 1);
        var hour = Box("Hour", Numbers(0, 23), start.Hour);
        var minute = Box("Minute", Numbers(0, 59), start.Minute);
        var clock = Box("Clock", new[] { Localizer.T("Runs on from this date"), Localizer.T("Stays at this date") }, game.RunAsDateFixed ? 1 : 0);
        var mode = Box("Date and time", new[] { Localizer.T("A date you choose"), Localizer.T("Counted from now") }, game.RunAsDateRelative ? 1 : 0);
        var unit = Box("Unit", new[] { "Seconds", "Minutes", "Hours", "Days", "Months", "Years" }.Select(Localizer.T),
            Math.Max(0, Array.IndexOf(ChronoFelonService.Units, game.RunAsDateUnit)));
        var direction = Box("Direction", new[] { Localizer.T("before now"), Localizer.T("after now") }, game.RunAsDateOffset > 0 ? 1 : 0);

        TextBox Field(string name, string text)
        {
            var field = new TextBox { Style = (Style)FindResource("ModernTextBox"), Text = text, FlowDirection = FlowDirection.LeftToRight };
            System.Windows.Automation.AutomationProperties.SetName(field, Localizer.T(name));
            return field;
        }
        CheckBox Check(string text, bool on, string tip) => new()
        {
            Content = text, IsChecked = on, ToolTip = tip, FontSize = 13, Margin = new Thickness(0, 0, 0, 10),
            VerticalAlignment = VerticalAlignment.Center, Foreground = ThemeBrushes.Get("Text.Primary"),
        };
        var amount = Field("Amount", Math.Abs((long)game.RunAsDateOffset).ToString(CultureInfo.InvariantCulture));
        var returns = Check("Return to the real date after (seconds)", game.RunAsDateReturnAfter > 0,
            "For a game that checks the date only when it starts. Each program counts from its own start.");
        var returnAfter = Field("Seconds", (game.RunAsDateReturnAfter > 0 ? game.RunAsDateReturnAfter : 10).ToString(CultureInfo.InvariantCulture));
        var immediate = Check("Set the date before the game starts", !game.RunAsDateLate,
            "On: the game never sees the real date. Off: the date is set once the game's window is up, for a game that does not start otherwise.");
        var admin = Check("Run as administrator", game.RunAsAdmin,
            "For a game that asks for it. Windows asks you each time, and the launcher cannot stop such a game.");
        var parameters = Field("Parameters", game.Arguments);
        var defaultFolder = Path.GetDirectoryName(DirectStartExe(game) ?? game.Exe) ?? game.Folder;
        var startIn = Field("Start in folder", game.WorkingFolder.Length > 0 ? game.WorkingFolder : defaultFolder);

        var preview = Txt("", 13, "Text.Secondary");
        DateTime Chosen()
        {
            var date = new DateTime(firstYear + year.SelectedIndex, month.SelectedIndex + 1, day.SelectedIndex + 1,
                hour.SelectedIndex, minute.SelectedIndex, 0);
            // The seconds have no field: they stay while the rest does.
            return date == start.AddSeconds(-start.Second) ? start : date;
        }
        static int Number(TextBox field) =>
            int.TryParse(field.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
        // What the window says now, and what is wrong with it (null = it can be saved).
        (GameEntry Settings, string? Problem) Read()
        {
            var settings = new GameEntry();
            settings.CopyDateSettings(game);
            settings.RunAsDateRelative = mode.SelectedIndex == 1;
            // The other kind of date is kept as it was, for when the player switches back.
            if (!settings.RunAsDateRelative) settings.RunAsDate = GameDate.Format(Chosen());
            else (settings.RunAsDateOffset, settings.RunAsDateUnit) =
                (direction.SelectedIndex == 1 ? Number(amount) : -Number(amount), ChronoFelonService.Units[unit.SelectedIndex]);
            settings.RunAsDateFixed = clock.SelectedIndex == 1;
            settings.RunAsDateReturnAfter = returns.IsChecked == true ? Number(returnAfter) : 0;
            settings.RunAsDateLate = immediate.IsChecked != true;
            settings.RunAsAdmin = admin.IsChecked == true;
            settings.Arguments = parameters.Text.Trim();
            var folder = startIn.Text.Trim().Trim('"');
            settings.WorkingFolder = folder.Length == 0 || string.Equals(Path.TrimEndingDirectorySeparator(folder),
                Path.TrimEndingDirectorySeparator(defaultFolder), StringComparison.OrdinalIgnoreCase) ? "" : folder;
            var problem = settings.RunAsDateRelative && Number(amount) == 0 ? "Type how far from now the date is, as a whole number."
                : ChronoFelonService.DateSeen(settings, DateTime.Now) == null ? "That is further than a clock can go."
                : returns.IsChecked == true && settings.RunAsDateReturnAfter == 0 ? "Type after how many seconds the real date returns."
                : settings.WorkingFolder.Length > 0 && !Directory.Exists(settings.WorkingFolder) ? "The Start in folder was not found."
                : null;
            return (settings, problem);
        }
        void ShowPreview()
        {
            var (settings, problem) = Read();
            preview.Text = problem != null ? Localizer.T(problem) : GameDateInWords(settings);
        }
        var fillingDays = false;
        void Changed()
        {
            if (!fillingDays) ShowPreview();
        }
        void MonthChanged()
        {
            var days = DateTime.DaysInMonth(firstYear + year.SelectedIndex, month.SelectedIndex + 1);
            if (day.Items.Count != days)
            {
                var keep = Math.Min(day.SelectedIndex, days - 1);
                fillingDays = true;   // new items clear the selection for a moment
                day.ItemsSource = Numbers(1, days).ToArray();
                day.SelectedIndex = keep;
                fillingDays = false;
            }
            ShowPreview();
        }
        year.SelectionChanged += (_, _) => MonthChanged();
        month.SelectionChanged += (_, _) => MonthChanged();
        foreach (var box in new[] { day, hour, minute, clock, unit, direction }) box.SelectionChanged += (_, _) => Changed();
        foreach (var field in new[] { amount, returnAfter, startIn }) field.TextChanged += (_, _) => ShowPreview();

        static Grid Row(params (string Label, FrameworkElement Box, double Width)[] fields)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            for (var i = 0; i < fields.Length; i++)
            {
                if (i > 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fields[i].Width, GridUnitType.Star) });
                var label = Txt(fields[i].Label, 13, "Text.Body");
                label.Margin = new Thickness(0, 0, 0, 4);
                var field = new StackPanel();
                field.Children.Add(label);
                field.Children.Add(fields[i].Box);
                Grid.SetColumn(field, i * 2);
                grid.Children.Add(field);
            }
            return grid;
        }

        var chosenDate = new StackPanel();
        chosenDate.Children.Add(Row(("Year", year, 1), ("Month", month, 1.4), ("Day", day, 0.8)));
        chosenDate.Children.Add(Row(("Hour", hour, 1), ("Minute", minute, 1)));
        var fromNow = Row(("Amount", amount, 0.8), ("Unit", unit, 1), ("Direction", direction, 1.2));
        void ShowMode()
        {
            chosenDate.Visibility = mode.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            fromNow.Visibility = mode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            returnAfter.IsEnabled = returns.IsChecked == true;
            ShowPreview();
        }
        mode.SelectionChanged += (_, _) => ShowMode();
        returns.Click += (_, _) => ShowMode();
        ShowMode();

        static DockPanel Beside(FrameworkElement right, FrameworkElement fill)
        {
            var panel = new DockPanel();
            right.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(right, Dock.Right);
            panel.Children.Add(right);
            panel.Children.Add(fill);
            return panel;
        }
        var browse = new Button { Content = "Browse", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(14, 6, 14, 6) };
        browse.Click += (_, _) =>
        {
            var picker = new Microsoft.Win32.OpenFolderDialog
            {
                Title = Localizer.T("Start in folder"), InitialDirectory = Directory.Exists(startIn.Text) ? startIn.Text : defaultFolder,
            };
            if (picker.ShowDialog(this) == true) startIn.Text = picker.FolderName;
        };
        returnAfter.Width = 90;
        returnAfter.VerticalAlignment = VerticalAlignment.Center;

        var win = NewDialog($"{game.Name}: {Localizer.T("Game Settings")}", 560, Math.Min(760, SystemParameters.WorkArea.Height - 40));
        var save = new Button { Content = "Save", Style = (Style)FindResource("PatriotRedButton"), Padding = new Thickness(18, 8, 18, 8),
            Margin = new Thickness(0, 0, 10, 0), IsDefault = true };
        var attach = new Button { Content = "Save and attach to the running game", Style = (Style)FindResource("SecondaryButton"),
            Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(0, 0, 10, 0),
            ToolTip = "Gives the date to the game while it already runs. Start the game its usual way first." };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true };
        bool Save()
        {
            var (settings, problem) = Read();
            if (problem != null)
            {
                LocBox.Show(win, problem, GamesCaption, MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }
            game.CopyDateSettings(settings);
            (game.Arguments, game.WorkingFolder) = (settings.Arguments, settings.WorkingFolder);
            _configService.Save(_config);
            win.Close();
            return true;
        }
        var attachNow = false;
        save.Click += (_, _) => Save();
        attach.Click += (_, _) => attachNow = Save();
        var body = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        body.Children.Add(Txt("Run as date", 18, "Text.Heading"));
        body.Children.Add(Txt("The game sees this date instead of today. Nothing else on the PC changes. A change applies the next time the game starts."));
        body.Children.Add(Row(("Date and time", mode, 1)));
        body.Children.Add(chosenDate);
        body.Children.Add(fromNow);
        body.Children.Add(Row(("Clock", clock, 1)));
        body.Children.Add(Beside(returnAfter, returns));
        body.Children.Add(preview);
        body.Children.Add(Txt("Start", 18, "Text.Heading"));
        body.Children.Add(immediate);
        body.Children.Add(admin);
        body.Children.Add(Row(("Parameters", parameters, 1)));
        body.Children.Add(Row(("Start in folder", Beside(browse, startIn), 1)));
        win.Content = DialogLayout(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, save, attach, cancel);
        win.ShowDialog();
        if (GameDirectPanel.IsVisible && SelectedGame == game)
        {
            GameArgsBox.Text = game.Arguments;
            ShowDirectOptionsNote(game);
        }
        RefreshChronoFelonGame();
        if (attachNow) _ = AttachChronoFelonAsync(game);
    }
}

// SPDX-License-Identifier: GPL-2.0-only
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// ChronoFelon's Game Settings: the date one game sees, and whether its clock runs on from there. Saved with the game
/// (GameEntry.RunAsDate, RunAsDateFixed), so each game has its own. Opened from the game's banner on Launch Games.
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
            : GameDate.Parse(game.RunAsDate) is { } date ? GameDateInWords(date, game.RunAsDateFixed)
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

    private static string GameDateInWords(DateTime date, bool keptThere) =>
        Localizer.T("The game will see") + " " + date.ToString("f") + ", "
        + Localizer.T(keptThere ? "kept there." : "then the clock runs on.");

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

        var preview = Txt("", 13, "Text.Secondary");
        DateTime Chosen()
        {
            var date = new DateTime(firstYear + year.SelectedIndex, month.SelectedIndex + 1, day.SelectedIndex + 1,
                hour.SelectedIndex, minute.SelectedIndex, 0);
            // The seconds have no field: they stay while the rest does.
            return date == start.AddSeconds(-start.Second) ? start : date;
        }
        void ShowPreview() => preview.Text = GameDateInWords(Chosen(), clock.SelectedIndex == 1);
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
        foreach (var box in new[] { day, hour, minute, clock }) box.SelectionChanged += (_, _) => Changed();
        ShowPreview();

        static Grid Row(params (string Label, ComboBox Box, double Width)[] fields)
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

        var win = NewDialog($"{game.Name}: {Localizer.T("Game Settings")}", 520, 480);
        var save = new Button { Content = "Save", Style = (Style)FindResource("PatriotRedButton"), Padding = new Thickness(18, 8, 18, 8),
            Margin = new Thickness(0, 0, 10, 0), IsDefault = true };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true };
        save.Click += (_, _) =>
        {
            game.RunAsDate = GameDate.Format(Chosen());
            game.RunAsDateFixed = clock.SelectedIndex == 1;
            _configService.Save(_config);
            win.Close();
        };
        var body = new StackPanel();
        body.Children.Add(Txt("Run as date", 18, "Text.Heading"));
        body.Children.Add(Txt("The game sees this date instead of today. Nothing else on the PC changes. A change applies the next time the game starts."));
        body.Children.Add(Row(("Year", year, 1), ("Month", month, 1.4), ("Day", day, 0.8)));
        body.Children.Add(Row(("Hour", hour, 1), ("Minute", minute, 1)));
        body.Children.Add(Row(("Clock", clock, 1)));
        body.Children.Add(preview);
        win.Content = DialogLayout(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, save, cancel);
        win.ShowDialog();
        RefreshChronoFelonGame();
    }
}

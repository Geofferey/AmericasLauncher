// SPDX-License-Identifier: GPL-2.0-only
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

// Launch Game and Other Runners have separate card lists but share the detail area on the right.
// Sidebar clicks, Home shortcuts and Quick Play all update the same selection. Its CurrentChanged
// event calls UpdateRunnerView so the banner, actions and console follow the same card.
public partial class MainWindow
{
    private readonly RunnerSelectionState _selection = new();
    private string? _revealedRunnerId;

    // CNF and LMB have cards without profiles. Use _selection.Current when an action also applies to them.
    private RunnerProfile? SelectedProfile => _selection.Current?.Profile;

    private void SyncRunnerNavigation()
    {
        // Launch Games shows this page too, with the game list (MainWindow.Games.cs). Leaving it for a runner list on
        // the same card raises no card change, so the lists and the name are put back here.
        var leftGames = _runnerPageShowsGames && !GamesPageOpen;
        _runnerPageShowsGames = GamesPageOpen;
        if (GamesPageOpen) { OpenGamesPage(); return; }
        SyncRunnerLists();
        if (leftGames && _selection.Current != null) UpdateRunnerView();
    }

    private bool _runnerPageShowsGames;

    private void SyncRunnerLists()
    {
        if (OtherRunnersNavButton.IsChecked == true)
        {
            // The previously selected row can be another CNF version while a
            // Launch Game installation still owns the shared panel.
            if (_selection.OtherRunnersCard is { } row && !CanRestoreCard(row))
            {
                RestoreOtherRunner(null);
                OtherRunnersBox.SelectedItem = _selection.OtherRunnersCard;
            }
            _selection.ShowOtherRunners();
            SyncPageRunnerStates();
        }
        else if (LaunchGameNavButton.IsChecked == true) OpenLaunchGamePage();
        else _selection.LeaveRunnerPages();
    }

    /// <summary>
    /// Runners: the Launch Game cards and the other runners in one list (MainWindow.RunnersList.cs). It reopens what
    /// was shown last: a CNF prompt or LMB left open, else the other runner shown last, else the first Launch Game card.
    /// </summary>
    private void OpenLaunchGamePage()
    {
        // Opening a specific card also checks the sidebar button. Its synchronous
        // navigation event must not replace the card requested by a shortcut.
        if (_selection.Current != null) return;
        if (_selection.TryResumeLaunchGame(CnfHoldsPage)) return;
        // The other runner shown last can be another CNF version while a
        // Launch Game installation still owns the shared panel.
        if (_selection.OtherRunnersCard is { } row && !CanRestoreCard(row)) RestoreOtherRunner(null);
        if (_selection.TryResumeOtherRunners())
        {
            SyncPageRunnerStates();
            return;
        }
        if (_runnerRegistry.DefaultLaunchGameCard is not { } first) return;

        // A missing profile can leave a CNF variant first in the list. Opening
        // it must not redirect an unfinished configuration to another folder.
        if (CanRestoreCard(first)) _selection.ShowLaunchGameCard(first);
        else OpenCnfCard(CnfActive);
    }

    private bool CanRestoreCard(RunnerCard card) => _selection.CanRestoreCard(card, CnfHoldsPage);

    // A hidden runner can still be using the shared controls. Quick Play and
    // command-line launches check for active operations before switching panels.
    private bool RunnerPanelsBusy => _cnfBusy || _cnfRunning || _vodkaMoving || _lmbPanel?.IsBusy == true;

    private bool TryShowRunnerProfile(RunnerProfile profile) =>
        !RunnerPanelsBusy && _runnerRegistry.FindCard(profile.Id) is { } card && TryShowCard(card);

    // Page affects only which list to select and which sidebar button to activate.
    // The caller can start an operation only if its exact card became current.
    private bool TryShowCard(RunnerCard card)
    {
        if (card.Page == RunnerPage.OtherRunners && !_otherRunners.Contains(card)) return false;
        if (card.Cnf is { } variant && CnfHoldsPage && variant != CnfActive) return false;
        if (!card.IsLmb && !HideLmbPanel()) return false;
        // On Launch Games the card is the game's runner: the page stays Launch Games.
        if (card.Page == RunnerPage.LaunchGame)
        {
            _selection.ShowLaunchGameCard(card);
            if (!GamesPageOpen) LaunchGameNavButton.IsChecked = true;
        }
        else
        {
            SelectOtherRunner(card);
            // On Launch Games nothing switches the page: show the card here, if it was selected.
            if (!GamesPageOpen) OtherRunnersNavButton.IsChecked = true;
            else if (_selection.OtherRunnersCard == card) _selection.ShowOtherRunners();
        }
        return _selection.Current == card;
    }

    // Home links open the runner's card and trigger its usual checks. Quick Play starts a game.
    private void HomeRunnerChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string runnerId }) return;
        // CNF can block a card change while waiting for input in its console.
        // The pending prompt can belong to a card on either runner page.
        if (CnfHoldsPage) OpenCnfCard(CnfActive);
        if (_runnerRegistry.FindCard(runnerId) is { } card) OpenRunnerCard(card);
    }

    private void OpenRunnerCard(RunnerCard card)
    {
        if (card.IsLmb) { SelectLmbRunner(); return; }
        if (CnfHoldsPage && card.Cnf != CnfActive)
        {
            LocBox.Show("Wait until CNF has finished.", "CNF", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var alreadySelected = _selection.Current == card;
        if (TryShowCard(card)) CheckClickedCard(card, alreadySelected);
    }

    // Selecting a profile already refreshes its version. Dedicated releases
    // and CNF need an explicit check on the first click as well as later ones.
    private void CheckClickedCard(RunnerCard card, bool alreadySelected)
    {
        if (_selection.Current != card || card.IsLmb) return;
        if (card.Cnf is { } variant)
        {
            var now = Environment.TickCount64;
            var repeated = _cnfLastClick.Runner == variant && now - _cnfLastClick.At < DoubleClickMs;
            _cnfLastClick = (variant, now);
            if (alreadySelected && repeated) return;
        }
        else if (!alreadySelected && DedicatedActionsFor(card.Profile) == null) return;

        _ = CheckSelectedRunnerAsync(card);
    }

    private void UpdateRunnerView()
    {
        ++_refreshCounter; // Ignore results still in flight for the previous card.
        if (_selection.Current is not { } card)
        {
            RunnerView.Visibility = Visibility.Collapsed;
            RunnerConsole.BindLog(null);
            return;
        }

        var isLaunchGame = card.Page == RunnerPage.LaunchGame;
        ShowRunnerLibrary(GamesPageOpen ? null : isLaunchGame);
        GameNoRunnerCard.Visibility = Visibility.Collapsed;
        GameDirectPanel.Visibility = Visibility.Collapsed;
        RunnerLogBox.Visibility = Visibility.Visible;
        LaunchBannerText.DataContext = card.Profile;

        ShowRunnerActions(card);
        BindRunnerConsole(card);
        RunnerView.Visibility = Visibility.Visible;

        if (card.IsLmb) EnsureLmbPanel();
        if (card.Cnf is { } runner) ShowCnfDetails(runner);
        else
        {
            RefreshRunnerCards();
            if (card.Profile is { } profile) ShowProfileDetails(profile);
        }
        ShowGameName();
    }

    /// <summary>The list on the left: Launch Game's (true), Other Runners' (false) or the games (null, Launch Games).</summary>
    private void ShowRunnerLibrary(bool? launchGame)
    {
        OtherRunnersLibrary.Visibility = launchGame == false ? Visibility.Visible : Visibility.Collapsed;
        LaunchGameLibrary.Visibility = launchGame == true ? Visibility.Visible : Visibility.Collapsed;
        GamesLibrary.Visibility = launchGame == null ? Visibility.Visible : Visibility.Collapsed;
        // The Actions panels share a grid cell. Only the visible list may receive a click.
        OtherRunnersUpdates.Visibility = OtherRunnersLibrary.Visibility;
        LaunchGameUpdates.Visibility = LaunchGameLibrary.Visibility;
        GamesActions.Visibility = GamesLibrary.Visibility;
    }

    /// <summary>On Launch Games the banner names the game; elsewhere the runner.</summary>
    private void ShowGameName()
    {
        var name = GameNameShown;
        if (name != null) RunnerBannerName.Text = name;
        else if (BindingOperations.GetBinding(RunnerBannerName, TextBlock.TextProperty) == null)
            RunnerBannerName.SetBinding(TextBlock.TextProperty, new Binding(nameof(RunnerProfile.DisplayName)));
        _lmbPanel?.ShowName(name);
        if (_selection.Current?.Cnf is { } cnf) CnfBannerName.Text = name ?? Localizer.T(CnfDisplayName(cnf));
        ShowGameArt();   // and its picture (MainWindow.Games.cs)
    }

    private void ShowProfileDetails(RunnerProfile profile)
    {
        if (_revealedRunnerId != profile.Id)
        {
            _revealedRunnerId = profile.Id;
            RevealBannerText(LaunchBannerText);
        }

        LaunchSummary.ScrollToTop();
        if (profile.Supports(RunnerCapability.FirstLaunchNotice)) UpdateVodkaFirstLaunchText(profile);
        UpdateRunnerLegendAndButtons(profile);
        _ = RefreshVersionAsync();
    }

    // The card determines which actions are available. A profile still uses the
    // standard action bar when its process owns a separate window for output.
    private void ShowRunnerActions(RunnerCard card)
    {
        LaunchSummary.Visibility = card.Profile != null ? Visibility.Visible : Visibility.Collapsed;
        Progress.Visibility = LaunchSummary.Visibility;
        CnfSummary.Visibility = card.Cnf != null ? Visibility.Visible : Visibility.Collapsed;
        CnfLmbHost.Visibility = card.IsLmb ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void RevealBannerText(FrameworkElement text)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var shift = new TranslateTransform(0, 10);
        text.RenderTransform = shift;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var time = TimeSpan.FromMilliseconds(220);
        text.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time) { EasingFunction = ease });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, time) { EasingFunction = ease });
    }

    private void RunnerDetails_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Reserve room for the input and two log lines even with the first-launch notice.
        var maxHeight = Math.Max(0, e.NewSize.Height - 116);
        LaunchSummary.MaxHeight = maxHeight;
        CnfSummary.MaxHeight = maxHeight;
        CnfLmbHost.MaxHeight = maxHeight;
    }
}

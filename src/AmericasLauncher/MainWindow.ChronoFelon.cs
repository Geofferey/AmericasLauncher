// SPDX-License-Identifier: GPL-2.0-only
using System.Windows;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// ChronoFelon on Runners: a runner for any game, which starts it with its clock set to another date. Install downloads
/// a release (Services/ChronoFelonService.cs). It needs a game and a date, so it plays from Launch Games
/// (MainWindow.GamesDirect.cs), where its card's main button leads.
/// </summary>
public partial class MainWindow
{
    private bool _chronoBusy;
    private string _chronoStatus = "";

    private bool ChronoFelonInstalled => ChronoFelonService.InstalledExe(_config.ChronoFelonTag) != null;

    private void ChronoFelonLog(string message) => _runnerLogs.Get(RunnerIds.ChronoFelon).Write(message);

    private PageRunnerActions ChronoFelonActions() => new(
        IsInstalled: () => ChronoFelonInstalled,
        IsBusy: () => _chronoBusy,
        IsRunning: () => false, // The game it starts is followed by its Launch Games entry.
        GetExecutablePath: () => ChronoFelonService.InstalledExe(_config.ChronoFelonTag) ?? "",
        GetVersionTag: () => _config.ChronoFelonTag,
        CheckInstalledVersionAsync: async tag => RunnerUpdateCheck.CompareTags(tag, (await ChronoFelonService.FetchLatestAsync()).Tag),
        ShowStatus: installed => RunnerColorLegendText.Text = _chronoStatus.Length > 0 ? _chronoStatus
            : installed ? "Installed. On Launch Games, choose ChronoFelon as a game's runner and set its date." : "Not installed. Click Install.",
        Install: () => _ = ChronoFelonInstallAsync(),
        CheckForUpdatesAsync: CheckChronoFelonAsync,
        Play: (_, _) => OpenChronoFelonGames(RunnerIds.ChronoFelon),
        OpenSettings: _ => OpenChronoFelonGames(RunnerIds.ChronoFelon),
        ReleasesUrl: ChronoFelonService.RepoUrl + "/releases")
    {
        PlayLabel = "▶  Launch Games",
        InstallToolTip = "Downloads the newest ChronoFelon release and checks its files.",
        CanUninstall = () => ChronoFelonInstalled
    };

    /// <summary>Its games are on Launch Games: the first one it plays is shown there, when there is one.</summary>
    private void OpenChronoFelonGames(string runnerId)
    {
        if (SelectedGame is not { } selected || !SameId(selected.RunnerId, runnerId))
            _selectedGameId = _config.Games.FirstOrDefault(g => SameId(g.RunnerId, runnerId))?.Id ?? _selectedGameId;
        GamesNavButton.IsChecked = true;
    }

    /// <summary>The built-in ChronoFelon, or a Custom Runner built from its repository.</summary>
    private bool IsChronoFelonRunner(string runnerId) =>
        SameId(runnerId, RunnerIds.ChronoFelon)
        || _runnerRegistry.FindProfile(runnerId) is { } profile && ChronoFelonService.IsCustomChronoFelon(profile);

    private bool UsesChronoFelon(GameEntry game) => IsChronoFelonRunner(game.RunnerId);

    /// <summary>The game's own exe starts (by itself or through ChronoFelon), instead of a runner that plays its files.</summary>
    private bool StartsDirectly(GameEntry game) => game.IsDirect || UsesChronoFelon(game);

    /// <summary>The clockblocker.exe of the game's own ChronoFelon, or null while that is not installed or built.</summary>
    private string? ChronoFelonExe(GameEntry game)
    {
        if (SameId(game.RunnerId, RunnerIds.ChronoFelon)) return ChronoFelonService.InstalledExe(_config.ChronoFelonTag);
        return _runnerRegistry.FindProfile(game.RunnerId) is { } profile && _runners.IsInstalled(profile) ? RunnerService.ExePath(profile) : null;
    }

    /// <summary>Downloads the newest release. From its card and from the page of a game that uses it. False when it was not installed.</summary>
    private async Task<bool> ChronoFelonInstallAsync()
    {
        if (_chronoBusy) return false;
        _chronoBusy = true;
        _chronoStatus = "Downloading ChronoFelon...";
        UpdatePageRunnerUi();
        RefreshChronoFelonGame();
        try
        {
            var release = await ChronoFelonService.FetchLatestAsync();
            var allowUnverified = release.SumsUrl == null
                && LocBox.Show("This ChronoFelon release has no SHA-256 list, so the download cannot be checked. Install it anyway?",
                    BuiltInRunners.ChronoFelon.Title, MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;
            if (release.SumsUrl == null && !allowUnverified)
            {
                _chronoStatus = "";
                return false;
            }
            await ChronoFelonService.PrepareAsync(release, allowUnverified);
            _config.ChronoFelonTag = release.Tag;
            _configService.Save(_config);
            if (_runnerRegistry.FindProfile(RunnerIds.ChronoFelon) is { } profile) SetPageUpdate(profile, false);
            _chronoStatus = "";
            ChronoFelonLog($"Installed {release.Tag} in {ChronoFelonService.Root}.");
            SyncPageRunnerStates();
            return true;
        }
        catch (Exception ex)
        {
            _chronoStatus = "Installation failed: " + ex.Message;
            ChronoFelonLog("[!!] " + _chronoStatus);
            return false;
        }
        finally
        {
            _chronoBusy = false;
            UpdatePageRunnerUi();
            RefreshChronoFelonGame();
        }
    }

    private async Task CheckChronoFelonAsync()
    {
        if (_chronoBusy || !ChronoFelonInstalled) return;
        _chronoBusy = true;
        _chronoStatus = "Checking for updates...";
        UpdatePageRunnerUi();
        try
        {
            var latest = await ChronoFelonService.FetchLatestAsync();
            var status = RunnerUpdateCheck.CompareTags(_config.ChronoFelonTag, latest.Tag);
            if (_runnerRegistry.FindProfile(RunnerIds.ChronoFelon) is { } profile)
                SetPageUpdate(profile, status == UpdateStatus.UpdateAvailable);
            _chronoStatus = status == UpdateStatus.UpdateAvailable
                ? $"{latest.Tag} is available. Use Install to update." : $"Up to date ({_config.ChronoFelonTag}).";
        }
        catch (Exception ex) { _chronoStatus = "Could not check for updates: " + ex.Message; }
        finally
        {
            _chronoBusy = false;
            ChronoFelonLog(_chronoStatus);
            UpdatePageRunnerUi();
        }
    }

    /// <summary>Uninstall: the downloaded releases go. Games that use it keep their date.</summary>
    private async Task DeleteChronoFelonAsync()
    {
        try
        {
            if (!await RemoveStorageFolderAsync(ChronoFelonService.Root, "Delete ChronoFelon's downloaded files? Your games and their dates stay.")) return;
            _config.ChronoFelonTag = "";
            _configService.Save(_config);
            _chronoStatus = "";
            SyncPageRunnerStates();
            UpdatePageRunnerUi();
        }
        catch (Exception ex)
        {
            LocBox.Show("Failed to delete ChronoFelon: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}

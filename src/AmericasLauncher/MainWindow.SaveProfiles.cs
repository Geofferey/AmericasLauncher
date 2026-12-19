// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

public partial class MainWindow
{
    private static readonly string SaveProfileRoot = Path.Combine(Paths.Root, "save-profiles");
    private readonly SaveProfiles _saveProfiles = new(SaveProfileRoot);
    private NamedSaveTarget? _runningSaveProfile;
    private FileStream? _namedRunnerLease;
    private Guid? _namedWriterId;

    private sealed record NamedSaveTarget(SaveProfiles.Profile Profile, string Root, string Title, string DefaultSaves)
    {
        internal string Saves => Path.Combine(Title, "saves");
        internal string Settings => Path.Combine(Title, "settings.ini");
        internal ProfileWriterSession Writer => new(Path.Combine(Path.GetDirectoryName(Root)!, "writer.json"));
    }

    private SaveProfiles.Catalog ReadSaveProfiles()
    {
        FolderTransfer.CheckPath(SaveProfileRoot);
        var index = Path.Combine(SaveProfileRoot, "profiles.json");
        FolderTransfer.CheckPath(index);
        return _saveProfiles.Read();
    }

    private NamedSaveTarget? NamedVodkaTarget(RunnerProfile profile, string gameExe)
    {
        if (!IsVodkaOnly(profile)) return null;
        var catalog = ReadSaveProfiles();
        if (catalog.Selected is not { } id) return null;
        var player = catalog.Profiles.SingleOrDefault(entry => entry.Id == id)
            ?? throw new IOException("The selected save profile is missing. Select another profile explicitly.");
        var defaultRoot = GuardedVodkaRoot(profile)
            ?? throw new IOException("Named save profiles require Vodka's ordinary launcher storage.");
        var root = _saveProfiles.DataRoot(id);
        FolderTransfer.CheckPath(root);
        if (!Directory.Exists(root) || new DriveInfo(Path.GetPathRoot(root)!).DriveFormat != "NTFS")
            throw new IOException("The private save profile folder is missing or is not on NTFS.");
        var title = VodkaDefaultSaves.TitleFolder(root, gameExe);
        var defaultTitle = VodkaDefaultSaves.TitleFolder(defaultRoot, gameExe);
        if (title == null || defaultTitle == null || Path.GetFileName(title) != "7952987A")
            throw new IOException("Cannot verify the selected Vodka game title for this profile.");
        var target = new NamedSaveTarget(player, root, title, Path.Combine(defaultTitle, "saves"));
        ValidateNamedSaveTarget(target);
        return target;
    }

    private bool TryNamedVodkaTarget(RunnerProfile? runner, out NamedSaveTarget? target)
    {
        target = null;
        if (runner == null || !IsVodkaOnly(runner)) return false;
        try
        {
            target = NamedVodkaTarget(runner, _config.GameExe);
            return target != null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return true; // An unavailable named selection must never become Default.
        }
    }

    private string VodkaSaveLabel => TryNamedVodkaTarget(_profiles.FirstOrDefault(IsVodkaOnly), out var target)
        ? string.Format(Localizer.T("Vodka ({0})"), target?.Profile.Name ?? Localizer.T("Unavailable"))
        : "Vodka";

    private static void ValidateNamedSaveTarget(NamedSaveTarget target)
    {
        FolderTransfer.CheckPath(target.Saves);
        FolderTransfer.CheckPath(target.Settings);
        FolderTransfer.CheckPath(Path.Combine(target.Title, "storage"));
        FolderTransfer.CheckPath(Path.Combine(Path.GetDirectoryName(target.Root)!, "writer.json"));
        FolderTransfer.CheckPath(target.DefaultSaves);
        SharedSaves.State? sharing;
        try { sharing = _sharedSaves.Read(); }
        catch (JsonException error) { throw new IOException("Cannot verify the Shared Saves configuration.", error); }
        if (sharing != null &&
            (sharing.Busy || sharing.Runners.Any(runner => runner.Id == "vodka"
                || StringComparer.OrdinalIgnoreCase.Equals(runner.Folder, target.DefaultSaves))))
            throw new IOException("Select Default to use the existing Shared Saves configuration.");
    }

    private static void RecoverNamedSaveTarget(NamedSaveTarget target)
    {
        ValidateNamedSaveTarget(target);
        ProfileSaveReplacement.Recover(target.Saves);
        if (!Directory.Exists(target.Saves))
            throw new IOException("The named profile saves folder is missing. Keep all recovery copies.");
        FolderTransfer.Measure(target.Root);
    }

    private static FileStream VerifyNamedRunner(RunnerProfile profile)
    {
        var executable = RunnerService.ExePath(profile);
        FolderTransfer.CheckPath(executable);
        var lease = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            const string verified = "185F9C0A669D08FD0C0A15D0C1CEE5BC3661D1EEAE5AAADB870FB01C43A14185";
            if (Convert.ToHexString(SHA256.HashData(lease)) != verified)
                throw new IOException("Named save profiles require the verified official Vodka v0.7.7 Windows executable. Select Default to use this runner.");
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private void EndNamedWriter()
    {
        if (_runningSaveProfile is { } target && _namedWriterId is { } id)
        {
            try
            {
                target.Writer.Recover(null, token => token == id, () => { });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Log(Localizer.T(error.Message));
            }
        }
        _namedWriterId = null;
        _namedRunnerLease?.Dispose();
        _namedRunnerLease = null;
    }

    private void UpdateSaveProfileButton(RunnerProfile? runner)
    {
        if (SaveProfileButton == null) return;
        SaveProfileButton.Visibility = runner != null && IsVodkaOnly(runner) ? Visibility.Visible : Visibility.Collapsed;
        if (SaveProfileButton.Visibility != Visibility.Visible) return;
        SaveProfileButton.IsEnabled = _launchCts == null;
        try
        {
            var catalog = ReadSaveProfiles();
            var selected = catalog.Profiles.FirstOrDefault(profile => profile.Id == catalog.Selected);
            OneClickPlayButton.ToolTip = _runningSaveProfile is { } running
                ? string.Format(Localizer.T("Playing as {0}"), running.Profile.Name)
                : selected == null ? null : string.Format(Localizer.T("Save profile: {0}"), selected.Name);
            SaveProfileButton.Content = _runningSaveProfile is { } active
                ? string.Format(Localizer.T("Playing as {0}"), active.Profile.Name)
                : catalog.Selected != null ? string.Format(Localizer.T("Save profile: {0}"),
                    selected?.Name ?? Localizer.T("Unavailable")) : catalog.Profiles.Length == 0 ? Localizer.T("Save profiles")
                    : string.Format(Localizer.T("Save profile: {0}"), Localizer.T("Default"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SaveProfileButton.Content = Localizer.T("Save profile unavailable");
        }
    }

    private void SaveProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (_launchCts != null || Selected is not { } runner || !IsVodkaOnly(runner)) return;
        try
        {
            var catalog = ReadSaveProfiles();
            var choices = new ComboBox { Margin = new Thickness(0, 6, 0, 10), DisplayMemberPath = "Name" };
            var defaultEntry = new SaveProfiles.Profile(Guid.Empty, Localizer.T("Default"));
            choices.ItemsSource = new[] { defaultEntry }.Concat(catalog.Profiles);
            choices.SelectedItem = catalog.Selected is { } id ? catalog.Profiles.SingleOrDefault(profile => profile.Id == id) : defaultEntry;
            var name = new TextBox { Margin = new Thickness(0, 6, 0, 10), MaxLength = 40 };
            var status = new TextBlock
            {
                Text = Localizer.T("New profiles start with fresh progression. Graphics settings are copied once if available. Controls use the game's defaults."),
                TextWrapping = TextWrapping.Wrap
            };
            var panel = new StackPanel { Margin = new Thickness(16) };
            var dialog = new Window
            {
                Owner = this, Title = Localizer.T("Save profiles"), Content = panel, Width = 420,
                SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize
            };
            panel.Children.Add(new TextBlock { Text = Localizer.T("Select a save profile") });
            panel.Children.Add(choices);
            panel.Children.Add(new TextBlock { Text = Localizer.T("New or updated profile name") });
            panel.Children.Add(name);
            panel.Children.Add(status);
            var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            panel.Children.Add(buttons);
            void AddButton(string text, Action action)
            {
                var button = new Button { Content = Localizer.T(text), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0) };
                button.Click += (_, _) =>
                {
                    try
                    {
                        using var gate = _sharedSaves.BeginPrivateMutation();
                        _ = ReadSaveProfiles();
                        action();
                        dialog.DialogResult = true;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        status.Text = Localizer.T(error.Message);
                    }
                };
                buttons.Children.Add(button);
            }
            AddButton("Select", () =>
            {
                if (choices.SelectedItem is not SaveProfiles.Profile chosen) throw new IOException("Select a save profile first.");
                _saveProfiles.Select(chosen.Id == Guid.Empty ? null : chosen.Id);
            });
            AddButton("Create", () =>
            {
                using var verified = VerifyNamedRunner(runner);
                var ordinary = GuardedVodkaRoot(runner) ?? throw new IOException("Named save profiles require Vodka's ordinary launcher storage.");
                var title = VodkaDefaultSaves.TitleFolder(ordinary, _config.GameExe);
                if (title == null || Path.GetFileName(title) != "7952987A")
                    throw new IOException("Cannot verify the selected Vodka game title for this profile.");
                var player = _saveProfiles.Create(name.Text, data =>
                {
                    var target = new NamedSaveTarget(defaultEntry, data, Path.Combine(data, Path.GetFileName(title)), Path.Combine(title, "saves"));
                    ValidateNamedSaveTarget(target);
                    string settings = Path.Combine(title, "settings.ini");
                    FolderTransfer.CheckPath(settings);
                    if (File.Exists(settings) && new FileInfo(settings).Length <= 1024 * 1024)
                    {
                        using var input = new FileStream(settings, FileMode.Open, FileAccess.Read, FileShare.Read);
                        if (input.Length > 1024 * 1024) throw new IOException("The Vodka settings file changed.");
                        Directory.CreateDirectory(target.Title);
                        using var copy = new FileStream(target.Settings, FileMode.CreateNew);
                        input.CopyTo(copy);
                    }
                    Directory.CreateDirectory(target.Saves);
                });
                _saveProfiles.Select(player.Id);
            });
            AddButton("Rename", () =>
            {
                if (choices.SelectedItem is not SaveProfiles.Profile chosen || chosen.Id == Guid.Empty)
                    throw new IOException("Select a named save profile first.");
                _saveProfiles.Rename(chosen.Id, name.Text);
            });
            dialog.ShowDialog();
            UpdateSaveProfileButton(runner);
            UpdateAutoSaveButtons();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LocBox.Show(Localizer.T(error.Message), "Save profiles", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}

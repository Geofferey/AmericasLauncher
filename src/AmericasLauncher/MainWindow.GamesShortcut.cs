// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// The Shortcut button of a game started directly (Launch Games). Two kinds, chosen in its dialog:
/// <list type="bullet">
/// <item>through Americas Launcher: "AmericasLauncher.exe" --play game:&lt;id&gt; [--close-on-start | --exit-on-close] [--tray],
/// so the launcher starts it as Launch Game does and follows it (play time, the running screen; MainWindow.CommandLine.cs);</item>
/// <item>the game alone: what Launch Game starts (the game's launcher or exe, its command line and Start in folder),
/// with no launcher involved.</item>
/// </list>
/// Either shows the game's icon: the one it was given (a shortcut's), else its exe's.
/// </summary>
public partial class MainWindow
{
    private void GameDirectShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } game || !StartsDirectly(game)) return;
        SaveDirectArguments();
        var launcher = Environment.ProcessPath;
        var start = DirectStartExe(game);

        CheckBox Box(string text, bool on) => new()
        {
            Content = text, IsChecked = on, Margin = new Thickness(0, 0, 0, 8), FontSize = 13, Foreground = ThemeBrushes.Get("Text.Primary")
        };
        RadioButton Kind(string text, bool on) => new()
        {
            Content = text, IsChecked = on, GroupName = "GameShortcutKind", Margin = new Thickness(0, 0, 0, 8), FontSize = 13,
            Foreground = ThemeBrushes.Get("Text.Primary")
        };
        var throughLauncher = Kind("Through Americas Launcher: play time and the running screen, as Launch Game here", true);
        var alone = Kind("The game alone: what Launch Game starts, without the launcher", false);
        var desktopBox = Box("Desktop", true);
        var startBox = Box("Start menu", true);
        var minimizedBox = Box("Keep the launcher minimized", true);
        var trayBox = Box("Start the launcher in the tray", false);
        var closeOnStartBox = Box("Close the launcher once the game has started", false);
        var closeBox = Box("Close the launcher when the game exits", true);
        var launcherOptions = new StackPanel();
        launcherOptions.Children.Add(Txt("While the game runs:", 13, "Text.Heading"));
        foreach (var box in new[] { minimizedBox, trayBox, closeOnStartBox, closeBox }) launcherOptions.Children.Add(box);
        void Refresh()
        {
            launcherOptions.IsEnabled = throughLauncher.IsChecked == true;
            minimizedBox.IsEnabled = trayBox.IsChecked != true;
            closeBox.IsEnabled = closeOnStartBox.IsChecked != true;
        }
        foreach (var toggle in new System.Windows.Controls.Primitives.ToggleButton[] { throughLauncher, alone, trayBox, closeOnStartBox })
        {
            toggle.Checked += (_, _) => Refresh();
            toggle.Unchecked += (_, _) => Refresh();
        }
        Refresh();

        var ok = new Button { Content = "Create", Style = (Style)FindResource("PatriotBlueButton"), Padding = new Thickness(18, 8, 18, 8), IsDefault = true };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        var win = NewDialog(ShortcutCaption, 520, 420);
        win.SizeToContent = SizeToContent.Height;
        var picked = false;
        ok.Click += (_, _) =>
        {
            if (desktopBox.IsChecked != true && startBox.IsChecked != true)
            {
                LocBox.Show(win, "Choose the Desktop, the Start menu or both.", ShortcutCaption, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            picked = true;
            win.Close();
        };
        win.Content = DialogLayout(new UIElement[]
        {
            Txt($"\"{game.Name}\"", 14, "Text.Heading"),
            Txt("The shortcut starts the game:"),
            throughLauncher,
            alone,
            Txt("Put it on:"),
            desktopBox,
            startBox,
            launcherOptions,
        }, ok, cancel);
        win.ShowDialog();
        if (!picked) return;

        // What the shortcut starts.
        string target, arguments, workingDir, description;
        var minimized = false;
        if (throughLauncher.IsChecked == true)
        {
            if (string.IsNullOrWhiteSpace(launcher) || !File.Exists(launcher))
            {
                LocBox.Show("Could not determine the launcher executable path.", ShortcutCaption, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var tray = trayBox.IsChecked == true;
            minimized = !tray && minimizedBox.IsChecked == true;
            arguments = $"--play {DirectGameKey(game)}"
                + (closeOnStartBox.IsChecked == true ? " --close-on-start" : closeBox.IsChecked == true ? " --exit-on-close" : "")
                + (tray ? " --tray" : "");
            (target, workingDir) = (launcher, Path.GetDirectoryName(launcher) ?? "");
            description = $"Starts {game.Name} through Americas Launcher.";
        }
        else
        {
            if (start == null)
            {
                LocBox.Show($"The launcher of {game.Name} is not there any more: {game.LauncherExe}. Choose it again, or clear it.",
                    ShortcutCaption, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            // As Launch Game starts it: with ChronoFelon, through its program and with the date.
            (var program, arguments) = ChronoFelonStart(game, start, game.Arguments);
            if (program == null)
            {
                LocBox.Show(arguments, ShortcutCaption, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            target = program;
            workingDir = Directory.Exists(game.WorkingFolder) ? game.WorkingFolder : Path.GetDirectoryName(start) ?? game.Folder;
            description = $"Starts {game.Name}.";
        }
        var (icon, iconIndex) = File.Exists(game.IconPath) ? (game.IconPath, game.IconIndex) : (game.Exe, 0);

        var folders = new List<string>();
        if (desktopBox.IsChecked == true) folders.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        if (startBox.IsChecked == true) folders.Add(Environment.GetFolderPath(Environment.SpecialFolder.Programs));
        var log = _runnerLogs.Get(DirectGameKey(game));
        var made = new List<string>();
        var errors = new List<string>();
        foreach (var folder in folders.Where(f => f.Length > 0))
        {
            var path = Path.Combine(folder, SafeFileName(game.Name) + ".lnk");
            try
            {
                ShortcutService.CreateLink(path, target, arguments, workingDir, icon, description, minimized, iconIndex);
                made.Add(path);
                log.Write($"Shortcut: {path} -> \"{target}\" {arguments}");
            }
            catch (Exception ex)
            {
                errors.Add($"{path}: {ex.Message}");
                log.Write($"[!!] Shortcut not written: {path}: {ex.Message}");
            }
        }
        var lines = new List<string>();
        if (made.Count > 0) lines.Add("Shortcut created:\n" + string.Join("\n", made));
        if (errors.Count > 0) lines.Add("Could not create:\n" + string.Join("\n", errors));
        LocBox.Show(string.Join("\n\n", lines), ShortcutCaption, MessageBoxButton.OK,
            errors.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }
}

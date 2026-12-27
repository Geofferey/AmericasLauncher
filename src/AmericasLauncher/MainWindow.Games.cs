// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AmericasLauncher.Models;
using AmericasLauncher.Services;
using Microsoft.Win32;

namespace AmericasLauncher;

/// <summary>
/// Launch Games: the games the player added (AppConfig.Games). It is the runner page (MainWindow.RunnerView.cs) with
/// the games in its list: a game opens the card of the runner that plays it, with that runner's buttons, settings and
/// log, and the banner shows the game's name. Selecting a game makes it the one the runners start.
/// Add picks a game's .exe, names it from the game's own files (Services/GameIdentity.cs) and asks for a runner; the
/// runner can be chosen or changed later under Actions. Copy lists the same game again, for another runner.
/// </summary>
public partial class MainWindow
{
    private const string GamesCaption = "Launch Games";
    private string _selectedGameId = "";
    private bool _gamesFilling;

    private bool GamesPageOpen => GamesNavButton?.IsChecked == true;

    /// <summary>The game's name for the banner while Launch Games shows its runner; null elsewhere.</summary>
    private string? GameNameShown => GamesPageOpen ? SelectedGame?.Name : null;

    /// <summary>The game picked on Launch Games; else the one the runners start now; else the first.</summary>
    private GameEntry? SelectedGame =>
        _config.Games.FirstOrDefault(g => g.Id == _selectedGameId)
        ?? _config.Games.FirstOrDefault(g => GamePaths.SameExecutableSelection(g.Exe, _config.GameExe))
        ?? _config.Games.FirstOrDefault();

    /// <summary>Shows the selected game: its runner's card, or what is missing.</summary>
    private void OpenGamesPage()
    {
        var game = SelectedGame;
        _selectedGameId = game?.Id ?? "";
        FillGamesList(game);
        if (game == null)
        {
            ShowGameWithoutRunner("No games yet",
                "Press Add game and select the game's .exe. Its name is read from the game's own files, and you choose the runner that plays it.");
            return;
        }
        FillGameRunnerBox(game, installedOnly: false);
        if (StartsDirectly(game))
        {
            ShowDirectGame(game);   // the game's own exe, directly or through ChronoFelon (MainWindow.GamesDirect.cs)
            return;
        }
        if (game.RunnerId.Length == 0 || _runnerRegistry.FindCard(game.RunnerId) is not { } card)
        {
            ShowGameWithoutRunner(game.Name, game.RunnerId.Length == 0
                ? "Choose the runner that plays this game under Actions, on the left."
                : "This game's runner is not available any more. Choose another one under Actions, on the left.");
            return;
        }
        if (!UseGameForRunners(game))
        {
            ShowGameWithoutRunner(game.Name, "The runners still start the other game. Select this game again to switch to it.");
            return;
        }

        var before = _selection.Current;
        OpenRunnerCard(card);
        if (_selection.Current != card)
        {
            ShowGameWithoutRunner(game.Name, $"{card.Title} cannot be opened while another runner is busy. Try again when it has finished.");
            return;
        }
        if (before == card) UpdateRunnerView();   // the same card raises no change: show the games list and name now
    }

    /// <summary>The runner page with the games list and a note in place of a runner.</summary>
    private void ShowGameWithoutRunner(string title, string text)
    {
        _selection.LeaveRunnerPages();
        RunnerConsole.BindLog(null);
        ShowRunnerLibrary(null);
        LaunchSummary.Visibility = Progress.Visibility = CnfSummary.Visibility = CnfLmbHost.Visibility = Visibility.Collapsed;
        RunnerLogBox.Visibility = Visibility.Collapsed;
        GameNoRunnerTitle.Text = title;
        GameNoRunnerText.Text = text;
        GameNoRunnerCard.Visibility = Visibility.Visible;
        GameDirectPanel.Visibility = Visibility.Collapsed;
        RunnerView.Visibility = Visibility.Visible;
        if (Localizer.Translating) Localizer.ApplyAll();
    }

    // ---- The list ------------------------------------------------------------------------------------------------

    private void FillGamesList(GameEntry? selected)
    {
        GamesCardList.Children.Clear();
        // The favourite first, as the starred runners are on Runners.
        foreach (var game in _config.Games.OrderByDescending(IsFavoriteGame))
            GamesCardList.Children.Add(GameListCard(game, game == selected));
    }

    // ---- The favourite: Quick Play on Home ------------------------------------------------------------------------

    private GameEntry? FavoriteGame => _config.Games.FirstOrDefault(IsFavoriteGame);

    private bool IsFavoriteGame(GameEntry game) => game.Id == _config.FavoriteGameId;

    /// <summary>
    /// One game can be the favourite. Starring it makes Quick Play on Home play it: the game becomes the one the runners
    /// start (so Home shows its picture) and its runner becomes Quick Play's. Un-starring leaves Quick Play as it is.
    /// </summary>
    private void ToggleFavoriteGame(GameEntry game)
    {
        if (IsFavoriteGame(game))
        {
            _config.FavoriteGameId = "";
            _configService.Save(_config);
            UpdateOneClickState();
            OpenGamesPage();
            return;
        }
        if (StartsDirectly(game))
        {
            LocBox.Show($"{game.Name} starts without a runner. Quick Play on Home plays a game with its runner, so it cannot be the favourite.",
                GamesCaption, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (game.RunnerId.Length == 0 || _runnerRegistry.FindCard(game.RunnerId) == null)
        {
            LocBox.Show($"Choose the runner that plays {game.Name} first, under Actions. Quick Play on Home plays the favourite with it.",
                GamesCaption, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!UseGameForRunners(game)) return;
        _config.FavoriteGameId = game.Id;
        UseFavoriteRunnerForQuickPlay();
        _selectedGameId = game.Id;
        OpenGamesPage();
    }

    /// <summary>Quick Play plays the favourite's runner. Saves the settings.</summary>
    private void UseFavoriteRunnerForQuickPlay()
    {
        if (FavoriteGame is { RunnerId.Length: > 0 } favorite && !SameId(_config.OneClickRunnerId, favorite.RunnerId))
        {
            _config.OneClickRunnerId = favorite.RunnerId;
            _quickPlayUpdateReady = false;
        }
        _configService.Save(_config);
        UpdateOneClickState();
    }

    /// <summary>
    /// Before Quick Play starts: the favourite becomes the game the runners start, when Quick Play still plays its
    /// runner. False when the player declines the change of Game Folder.
    /// </summary>
    private bool UseFavoriteForQuickPlay() =>
        FavoriteGame is not { } favorite || !SameId(favorite.RunnerId, _config.OneClickRunnerId) || UseGameForRunners(favorite);

    /// <summary>Home's line for Quick Play: the favourite and its runner, when Quick Play plays them.</summary>
    private string? FavoriteQuickPlayText(RunnerCard card) =>
        FavoriteGame is { } favorite && SameId(favorite.RunnerId, card.RunnerId) ? $"{favorite.Name} with {card.Title}" : null;

    private Button FavoriteStar(GameEntry game)
    {
        var favorite = IsFavoriteGame(game);
        var glyph = new TextBlock { Text = favorite ? "\uE735" : "\uE734", FontSize = 14 };
        glyph.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icon");
        var star = new Button
        {
            Style = (Style)FindResource("CardStarButton"), Content = glyph, Width = 24, Height = 24, Margin = new Thickness(6, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center, Opacity = favorite ? 1 : 0.55,
            ToolTip = favorite ? "Favourite: Quick Play on Home plays it. Click to remove." : "Make this the favourite: Quick Play on Home plays it."
        };
        if (favorite) star.SetResourceReference(ForegroundProperty, "Accent.Gold");
        AutomationProperties.SetName(star, "Favourite");
        star.Click += (_, e) =>
        {
            e.Handled = true;   // the card itself does not open
            ToggleFavoriteGame(game);
        };
        return star;
    }

    /// <summary>A card like a runner's on Launch Game: the game's logo, its name and the runner that plays it.</summary>
    private Button GameListCard(GameEntry game, bool selected)
    {
        var info = GameIdentity.Detect(game.Exe, game.Folder);
        var tile = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        tile.SetResourceReference(Border.BackgroundProperty, "Surface.Elevated");
        // The icon the game was given (a shortcut's), else the logo its manifest names, else the icon inside its exe.
        if (game.IconPath.Length > 0 && LoadFileIcon(game.IconPath, game.IconIndex) is { } chosen)
            tile.Background = new ImageBrush(chosen) { Stretch = Stretch.Uniform, Viewport = new Rect(0.1, 0.1, 0.8, 0.8) };
        else if (LoadGameImage(info.Logo) is { } logo) tile.Background = new ImageBrush(logo) { Stretch = Stretch.UniformToFill };
        else if (LoadExeIcon(game.Exe) is { } icon)
            tile.Background = new ImageBrush(icon) { Stretch = Stretch.Uniform, Viewport = new Rect(0.1, 0.1, 0.8, 0.8) };
        else
        {
            var glyph = new TextBlock { Text = "\uE7FC", FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            glyph.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icon");
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "Text.Muted");
            tile.Child = glyph;
        }

        var title = new TextBlock { Text = game.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetResourceReference(TextBlock.FontSizeProperty, "Type.BodyStrong");
        title.SetResourceReference(TextBlock.ForegroundProperty, "Text.Heading");
        var runner = new TextBlock
        {
            Text = game.RunnerId.Length == 0 ? "No runner yet" : GameRunnerTitle(game.RunnerId),
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0)
        };
        runner.SetResourceReference(TextBlock.FontSizeProperty, "Type.Caption");
        runner.SetResourceReference(TextBlock.ForegroundProperty, "Text.Muted");
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(title);
        text.Children.Add(runner);

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        row.Children.Add(tile);
        row.Children.Add(text);
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var star = FavoriteStar(game);
        Grid.SetColumn(star, 2);
        row.Children.Add(star);

        // CnfVariantCard highlights the card whose Tag is "Selected", as on Launch Game.
        var card = new Button { Style = (Style)FindResource("CnfVariantCard"), Content = row, Tag = selected ? "Selected" : null };
        AutomationProperties.SetName(card, game.Name);
        card.Click += (_, _) =>
        {
            _selectedGameId = game.Id;
            OpenGamesPage();
        };
        return card;
    }

    private (string Path, ImageSource? Image) _gameArt = ("", null);

    /// <summary>The game's own picture (the splash its manifest names) while Launch Games shows it; else null.</summary>
    private ImageSource? GameArtShown()
    {
        if (!GamesPageOpen || SelectedGame is not { } game) return null;
        var path = GameIdentity.Detect(game.Exe, game.Folder).Splash;
        if (path != _gameArt.Path) _gameArt = (path, LoadGameImage(path));
        return _gameArt.Image;
    }

    /// <summary>
    /// The banners show the game's picture on Launch Games when the game has one, and the runner's own art everywhere
    /// else: the cover (MainWindow.CoverArt.cs), or without one the art UpdateBannerArt chose.
    /// </summary>
    private void ShowGameArt()
    {
        var art = GameArtShown();
        if (_keyArtCover is { } cover)
        {
            _launchKeyArt?.Invoke(art ?? cover);
            _cnfKeyArt?.Invoke(art ?? cover);
        }
        else if ((art ?? _bannerArt) is { } picture)
        {
            LaunchBanner.Background = LaunchBannerArt;
            CnfBanner.Background = CnfBannerArt;
            PinBannerArt(LaunchBanner, LaunchBannerArt, picture, 1400, 0.5, -40, 160);
            PinBannerArt(CnfBanner, CnfBannerArt, picture, 1400, 0.5, -40, 160);
        }
        else
        {
            LaunchBannerArt.ImageSource = CnfBannerArt.ImageSource = null;
            LaunchBanner.SetResourceReference(BackgroundProperty, "Surface.Card");
            CnfBanner.SetResourceReference(BackgroundProperty, "Surface.Card");
        }
        _lmbPanel?.ShowArt(art);
    }

    /// <summary>An image the game ships (its logo or splash), read once into memory; null when there is none.</summary>
    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHDefExtractIconW(string iconFile, int index, uint flags, out IntPtr large, IntPtr small, uint size);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    /// <summary>The first icon inside the exe, at up to 256 pixels; null when it has none or cannot be read.</summary>
    private static BitmapSource? LoadExeIcon(string exe) => GamePaths.GameExeExists(exe) ? LoadFileIcon(exe, 0) : null;

    /// <summary>
    /// An icon from an .ico, .exe or .dll, at up to 256 pixels; <paramref name="index"/> as a shortcut gives it (from 0,
    /// or a resource ID when negative). Null when there is none or it cannot be read.
    /// </summary>
    private static BitmapSource? LoadFileIcon(string file, int index)
    {
        if (!File.Exists(file)) return null;
        // 0 = S_OK; 1 (S_FALSE) means the file has no icon. The size's low word is the large icon's.
        if (SHDefExtractIconW(file, index, 0, out var icon, IntPtr.Zero, 256) != 0 || icon == IntPtr.Zero) return null;
        try
        {
            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch (Exception) { return null; }   // a broken icon only means no art
        finally { DestroyIcon(icon); }
    }

    private static BitmapImage? LoadGameImage(string path)
    {
        if (path.Length == 0) return null;
        try
        {
            using var stream = File.OpenRead(path);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;   // the file is not kept open
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception) { return null; }   // an unreadable or broken image only means no art
    }

    // ---- The runner ----------------------------------------------------------------------------------------------

    /// <summary>The runners a game can be given: the installed ones, and the one it has now even when it is not installed.</summary>
    private List<RunnerCard> GameRunnerChoices(string currentId, bool installedOnly = true) =>
        _runnerRegistry.SteamCards(_config.AddedCustomRunners)
            .Where(card => card.Definition.Id != RunnerIds.ChronoFelon)   // always offered, installed or not
            .Where(card => SameId(card.RunnerId, currentId) || (installedOnly && CardInstalled(card)))
            .ToList();

    private string GameRunnerTitle(string id) =>
        id == GameEntry.DirectRunnerId ? "Starts directly"
        : _runnerRegistry.FindCard(id)?.Title ?? id;

    // As Settings > Steam: at first only the game's own runner is listed, the installed ones when the list opens.
    private void FillGameRunnerBox(GameEntry game, bool installedOnly)
    {
        _gamesFilling = true;
        try
        {
            GameRunnerBox.Items.Clear();
            GameRunnerBox.Items.Add(new ComboBoxItem { Content = "Choose a runner", Tag = "" });
            GameRunnerBox.Items.Add(new ComboBoxItem { Content = "Start the game directly", Tag = GameEntry.DirectRunnerId });
            GameRunnerBox.Items.Add(new ComboBoxItem { Content = "ChronoFelon (another date)", Tag = GameEntry.ChronoFelonRunnerId });
            foreach (var card in GameRunnerChoices(game.RunnerId, installedOnly))
                GameRunnerBox.Items.Add(new ComboBoxItem { Content = card.Title, Tag = card.RunnerId });
            GameRunnerBox.SelectedItem = GameRunnerBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => SameId((string)i.Tag, game.RunnerId))
                ?? GameRunnerBox.Items[0];
        }
        finally { _gamesFilling = false; }
    }

    private void GameRunnerBox_DropDownOpened(object? sender, EventArgs e)
    {
        if (SelectedGame is { } game) FillGameRunnerBox(game, installedOnly: true);
    }

    private void GameRunnerBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_gamesFilling || SelectedGame is not { } game || GameRunnerBox.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        if (SameId(id, game.RunnerId)) return;
        game.RunnerId = id;
        if (IsFavoriteGame(game) && id.Length > 0) UseFavoriteRunnerForQuickPlay();   // Quick Play follows the favourite
        else _configService.Save(_config);
        // Open the new runner after the drop-down has closed: replacing its items while it handles the click would reopen it.
        Dispatcher.BeginInvoke(OpenGamesPage);
    }

    /// <summary>
    /// Makes the game the one the runners start (Game Folder and Game Executable). A different Game Folder also
    /// changes where some runners are installed, so that is asked first.
    /// </summary>
    /// <summary>
    /// Hands this entry's game to the runner that plays it: the runner is pointed at the entry's folder and exe. The game
    /// belongs to its Launch Games entry, so nothing is asked. A runner that cannot play the game says so itself.
    /// </summary>
    private bool UseGameForRunners(GameEntry game)
    {
        var sameFolder = string.Equals(Path.TrimEndingDirectorySeparator(_config.GameFolder), Path.TrimEndingDirectorySeparator(game.Folder),
            StringComparison.OrdinalIgnoreCase);
        if (!sameFolder || !GamePaths.SameExecutableSelection(game.Exe, _config.GameExe)) SaveGamePaths(game.Folder, game.Exe);
        return true;
    }

    // ---- Actions -------------------------------------------------------------------------------------------------

    private void AddGame_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = Localizer.T("Select the game's .exe, or a shortcut to it"),
            Filter = Localizer.T("Game or shortcut (*.exe, *.lnk)") + "|*.exe;*.lnk",
            DereferenceLinks = false,   // the shortcut itself: its arguments, start-in folder and icon are the game's
        };
        if (dlg.ShowDialog(this) != true) return;
        var exe = dlg.FileName;
        ShortcutService.LinkInfo? link = null;
        if (Path.GetExtension(exe).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            link = ShortcutService.ReadLink(exe);
            if (link == null || !GamePaths.GameExeExists(link.Target))
            {
                LocBox.Show("That shortcut does not start an .exe on this PC. Select the game's .exe, or a shortcut to it.", GamesCaption,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            // A shortcut can start the game through something else (its launcher, a tool): the game is the exe its
            // icon or arguments name, and what the shortcut starts becomes its launcher (Services/ShortcutGame.cs).
            exe = ShortcutGame.RealGame(link) ?? link.Target;
        }
        if (!GamePaths.GameExeExists(exe) || Path.GetDirectoryName(exe) is not { } folder) return;
        if (GamePaths.IsLauncherOrRunner(exe))
        {
            LocBox.Show("That .exe is the launcher or a runner, not a game. Select the game's own .exe.", GamesCaption,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var info = GameIdentity.Detect(exe, folder);
        var game = new GameEntry { Id = GameEntry.NewId(), Name = info.Name, Folder = folder, Exe = exe };
        if (link != null)
        {
            var throughLauncher = !string.Equals(exe, link.Target, StringComparison.OrdinalIgnoreCase);
            if (throughLauncher) game.LauncherExe = link.Target;   // it gets the shortcut's arguments, as the shortcut does
            game.Arguments = link.Arguments;
            game.WorkingFolder = Directory.Exists(link.WorkingDir) ? link.WorkingDir : "";
            if (File.Exists(link.IconPath)) (game.IconPath, game.IconIndex) = (link.IconPath, link.IconIndex);
            // A shortcut's name was given to it: better than a launcher's own name or the folder's. A game's manifest or
            // Steam still names it first, and so does the game's own exe when the shortcut starts it through a launcher.
            var named = throughLauncher
                ? info.NameSource is GameIdentity.FromGameConfig or GameIdentity.FromAppxManifest or GameIdentity.FromSteam or GameIdentity.FromVersionInfo
                : info.NameSource is GameIdentity.FromGameConfig or GameIdentity.FromAppxManifest or GameIdentity.FromSteam;
            if (!named) game.Name = Path.GetFileNameWithoutExtension(dlg.FileName);
        }
        game.RunnerId = PickGameRunner(game.Name) ?? "";
        // The runners play the 64-bit game only. A 32-bit program is set to start directly instead of being turned away.
        if (game.RunnerId.Length > 0 && !StartsDirectly(game) && GamePaths.Is32BitProgram(exe))
        {
            game.RunnerId = GameEntry.DirectRunnerId;
            LocBox.Show($"{game.Name} is a 32-bit program, which the runners do not play, so it is set to start directly. You can change its runner under Actions.",
                GamesCaption, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        _config.Games.Add(game);
        _configService.Save(_config);
        _selectedGameId = game.Id;
        OpenGamesPage();
    }

    /// <summary>Asks which runner plays the game. Null when the player chooses later.</summary>
    private string? PickGameRunner(string gameName)
    {
        var choices = GameRunnerChoices("");
        string? picked = null;
        var win = NewDialog(GamesCaption, 420, 230 + 40 * choices.Count);
        var stack = new StackPanel();
        stack.Children.Add(Txt(choices.Count == 0
            ? $"Start {gameName} directly, or install a runner on the Runners page and choose it under Actions."
            : $"Which runner plays {gameName}? A game that needs none starts directly. You can change it at any time under Actions."));
        // A game that runs by itself: its own exe, with its own command line.
        var direct = new Button
        {
            Content = "Start the game directly", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8),
            Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left
        };
        direct.Click += (_, _) => { picked = GameEntry.DirectRunnerId; win.Close(); };
        stack.Children.Add(direct);
        var chrono = new Button
        {
            Content = "ChronoFelon (another date)", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8),
            Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left
        };
        chrono.Click += (_, _) => { picked = GameEntry.ChronoFelonRunnerId; win.Close(); };
        stack.Children.Add(chrono);
        foreach (var c in choices)
        {
            var card = c;
            var button = new Button
            {
                Content = card.Title, Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8),
                Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left
            };
            button.Click += (_, _) => { picked = card.RunnerId; win.Close(); };
            stack.Children.Add(button);
        }
        var later = new Button { Content = "Choose later", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true };
        later.Click += (_, _) => win.Close();
        win.Content = DialogLayout(new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, later);
        win.ShowDialog();
        return picked;
    }

    /// <summary>The same game again, for another runner: the copy has no runner until one is picked.</summary>
    private void GameCopy_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } game) return;
        var copy = new GameEntry
        {
            Id = GameEntry.NewId(), Name = game.Name, NameSetByPlayer = game.NameSetByPlayer, Folder = game.Folder, Exe = game.Exe,
            Arguments = game.Arguments, WorkingFolder = game.WorkingFolder, IconPath = game.IconPath, IconIndex = game.IconIndex,
            LauncherExe = game.LauncherExe,
        };
        copy.CopyDateSettings(game);
        copy.RunnerId = PickGameRunner(copy.Name) ?? "";
        _config.Games.Insert(_config.Games.IndexOf(game) + 1, copy);
        _configService.Save(_config);
        _selectedGameId = copy.Id;
        OpenGamesPage();
    }

    private void GameRename_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } game) return;
        var name = AskText("Rename game", "Name for this game:", game.Name)?.Trim();
        if (string.IsNullOrEmpty(name) || name == game.Name) return;
        game.Name = name;
        game.NameSetByPlayer = true;
        _configService.Save(_config);
        OpenGamesPage();
    }

    /// <summary>Takes the game off the list. Its files, saves and runner stay as they are.</summary>
    private void GameRemove_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } game) return;
        var answer = LocBox.Show($"Remove {game.Name} from Launch Games? Only the entry goes: the game's files, its saves and the runner stay as they are.",
            GamesCaption, MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK) return;
        var index = _config.Games.IndexOf(game);
        _config.Games.Remove(game);
        if (IsFavoriteGame(game)) _config.FavoriteGameId = "";   // Quick Play keeps its runner
        _configService.Save(_config);
        _selectedGameId = _config.Games.Count == 0 ? "" : _config.Games[Math.Min(index, _config.Games.Count - 1)].Id;
        OpenGamesPage();
    }
}

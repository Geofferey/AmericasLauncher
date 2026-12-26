// SPDX-License-Identifier: GPL-2.0-only
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace AmericasLauncher;

/// <summary>
/// Runners: one list with the Launch Game cards and every other runner, under one item in the side pane.
/// The runner page keeps its two lists and the code that shows one or the other (MainWindow.RunnerView.cs). Their
/// contents move into one scroll area, shown whenever either list would be, so a card of either part opens on the
/// same page. Other Runners stays in the side pane's markup, hidden: code that opens one of its runners still checks
/// it, and it hands the card to Runners.
/// </summary>
public partial class MainWindow
{
    private ScrollViewer? _runnersLibrary;

    /// <summary>Once, before the lists are filled: the Launch Game cards, then the other runners, in one scroll area.</summary>
    private void MergeRunnerLists()
    {
        if (_runnersLibrary != null) return;
        LaunchGameLibrary.Content = null;     // LaunchGameCardList
        OtherRunnersLibrary.Content = null;   // OtherRunnersBox
        var list = new StackPanel();
        list.Children.Add(LaunchGameCardList);
        list.Children.Add(OtherRunnersBox);
        _runnersLibrary = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = list,
        };
        Grid.SetColumn(_runnersLibrary, Grid.GetColumn(LaunchGameLibrary));
        var page = (Panel)LaunchGameLibrary.Parent;
        page.Children.Insert(page.Children.IndexOf(LaunchGameLibrary) + 1, _runnersLibrary);

        // The page still shows Launch Game's list or Other Runners': either one shows the merged list.
        void Show() => _runnersLibrary.Visibility =
            LaunchGameLibrary.Visibility == Visibility.Visible || OtherRunnersLibrary.Visibility == Visibility.Visible
                ? Visibility.Visible : Visibility.Collapsed;
        var visibility = DependencyPropertyDescriptor.FromProperty(VisibilityProperty, typeof(ScrollViewer));
        visibility.AddValueChanged(LaunchGameLibrary, (_, _) => Show());
        visibility.AddValueChanged(OtherRunnersLibrary, (_, _) => Show());
        Show();

        // Only the shown card is highlighted: after the page has shown a card, the other runners' list follows it.
        _selection.CurrentChanged += SyncOtherRunnersHighlight;
    }

    /// <summary>A runner of the other part was opened (TryShowCard checks this item): show it, and Runners takes the side pane.</summary>
    private void OtherRunnersNav_Checked(object sender, RoutedEventArgs e)
    {
        if (_selection.OtherRunnersCard != null) _selection.ShowOtherRunners();
        SyncPageRunnerStates();
        LaunchGameNavButton.IsChecked = true;
    }
}

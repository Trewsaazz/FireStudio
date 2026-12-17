using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using FireStudio.App.Updates;

namespace FireStudio.App.Features.Preferences;

// Tools › Preferences: Appearance, Editor, Scripts, Debugger and License pages, changes applied as they are made. A page taller
// than the window scrolls, and each page opens at its top.
public partial class PreferencesDialog : Window
{
    public PreferencesDialog(PreferencesViewModel preferences)
    {
        InitializeComponent();
        DataContext = preferences;

        // The Store updates the packaged app, so there is no update check to switch off.
        if (AppPackage.IsPackaged)
            UpdatesCheck.Visibility = Visibility.Collapsed;

        // The themes in a Dark group and a Light group.
        var themes = new ListCollectionView(preferences.Themes.ToList());
        themes.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ThemeChoice.Group)));
        ThemeTiles.ItemsSource = themes;
    }

    // Shows the page at this index (0 Appearance, 1 Editor, 2 Scripts, 3 Debugger, 4 License).
    public void ShowPage(int index) => Pages.SelectedIndex = index;

    private void OnPageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AppearancePage is null || EditorPage is null || ScriptsPage is null || DebuggerPage is null || LicensePage is null)
            return;
        AppearancePage.Visibility = Pages.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        EditorPage.Visibility = Pages.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        ScriptsPage.Visibility = Pages.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        DebuggerPage.Visibility = Pages.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        LicensePage.Visibility = Pages.SelectedIndex == 4 ? Visibility.Visible : Visibility.Collapsed;
        PageScroller.ScrollToTop();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}

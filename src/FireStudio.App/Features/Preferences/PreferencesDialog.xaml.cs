using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using FireStudio.App.Commands;
using FireStudio.App.Theming;
using FireStudio.App.Updates;

namespace FireStudio.App.Features.Preferences;

// Tools › Preferences: Appearance, Editor, Scripts, Debugger, Shortcuts and License pages, changes applied as they are made.
// A page taller than the window scrolls, and each page opens at its top.
public partial class PreferencesDialog : Window
{
    private readonly PreferencesViewModel _preferences;
    private readonly IThemeService? _themes;

    public PreferencesDialog(PreferencesViewModel preferences, IThemeService? themes = null)
    {
        _preferences = preferences;
        _themes = themes;
        InitializeComponent();
        DataContext = preferences;

        // The Store updates the packaged app, so there is no update check to switch off.
        if (AppPackage.IsPackaged)
            UpdatesCheck.Visibility = Visibility.Collapsed;

        // The themes in a Dark group and a Light group.
        var choices = new ListCollectionView(preferences.Themes.ToList());
        choices.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ThemeChoice.Group)));
        ThemeTiles.ItemsSource = choices;
    }

    // Shows the page at this index (0 Appearance, 1 Editor, 2 Scripts, 3 Debugger, 4 Shortcuts, 5 License).
    public void ShowPage(int index) => Pages.SelectedIndex = index;

    private void OnPageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AppearancePage is null || EditorPage is null || ScriptsPage is null
            || DebuggerPage is null || ShortcutsPage is null || LicensePage is null)
            return;
        AppearancePage.Visibility = Pages.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        EditorPage.Visibility = Pages.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        ScriptsPage.Visibility = Pages.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        DebuggerPage.Visibility = Pages.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        ShortcutsPage.Visibility = Pages.SelectedIndex == 4 ? Visibility.Visible : Visibility.Collapsed;
        LicensePage.Visibility = Pages.SelectedIndex == 5 ? Visibility.Visible : Visibility.Collapsed;
        PageScroller.ScrollToTop();
    }

    private void OnShortcutInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Tab && (Keyboard.Modifiers & ~ModifierKeys.Shift) == ModifierKeys.None)
            return;

        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && _preferences.HasShortcutConflict)
        {
            _preferences.CancelPendingShortcut();
            e.Handled = true;
            return;
        }

        if (KeyGestures.TryFromKeyEvent(e, out var gesture))
        {
            _preferences.CaptureShortcut(gesture);
            e.Handled = true;
            return;
        }

        if (key is not (Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin
            or Key.System or Key.DeadCharProcessed or Key.ImeProcessed))
        {
            _preferences.CaptureShortcut(null, invalidKey: true);
            e.Handled = true;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnOpenCustomTheme(object sender, RoutedEventArgs e) =>
        new CustomThemeDialog(_preferences.CustomTheme, _themes) { Owner = this }.ShowDialog();
}

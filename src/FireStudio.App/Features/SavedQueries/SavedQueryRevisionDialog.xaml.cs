using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace FireStudio.App.Features.SavedQueries;

public sealed record RevisionListItem(SavedQueryRevision Revision, string DisplayTime);

public partial class SavedQueryRevisionDialog : Window
{
    public SavedQueryRevisionDialog(string queryTitle, string currentSql, IReadOnlyList<SavedQueryRevision> revisions)
    {
        InitializeComponent();
        HeaderText.Text = queryTitle;
        CurrentSqlBox.Text = currentSql;
        var items = revisions
            .Select(r => new RevisionListItem(r, r.SavedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)))
            .ToList();
        RevisionsList.ItemsSource = items;
        if (items.Count > 0)
            RevisionsList.SelectedIndex = 0;
    }

    public SavedQueryRevision? RestoredRevision { get; private set; }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RevisionsList.SelectedItem is RevisionListItem item)
        {
            SelectedSqlBox.Text = item.Revision.Sql;
            RestoreButton.IsEnabled = true;
        }
        else
        {
            SelectedSqlBox.Text = string.Empty;
            RestoreButton.IsEnabled = false;
        }
    }

    private void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        if (RevisionsList.SelectedItem is RevisionListItem item)
        {
            RestoredRevision = item.Revision;
            DialogResult = true;
        }
    }
}

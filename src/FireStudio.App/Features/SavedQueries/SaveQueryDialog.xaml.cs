using System.Windows;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.SavedQueries;

public sealed record SaveQueryLibraryTarget(Guid? LibraryId, string Label)
{
    public override string ToString() => Label;
}

public sealed record SaveQueryScopeOption(Guid? ConnectionId, string Label)
{
    public override string ToString() => Label;
}

public sealed record SaveQueryRequest(
    string SuggestedTitle,
    string Sql,
    string SuggestedFolder,
    IReadOnlyList<string> SuggestedTags,
    IReadOnlyList<SaveQueryScopeOption> Scopes,
    Guid? DefaultConnectionId,
    IReadOnlyList<SaveQueryLibraryTarget> Libraries);

public sealed record SaveQueryResult(
    string Title,
    string Description,
    string Folder,
    IReadOnlyList<string> Tags,
    Guid? ConnectionId,
    Guid? TargetLibraryId);

public partial class SaveQueryDialog : Window
{
    private readonly IReadOnlyList<SaveQueryScopeOption> _scopes;
    private readonly IReadOnlyList<SaveQueryLibraryTarget> _libraries;

    public SaveQueryDialog(SaveQueryRequest request)
    {
        InitializeComponent();
        _scopes = request.Scopes;
        _libraries = request.Libraries;

        TitleBox.Text = request.SuggestedTitle;
        FolderBox.Text = request.SuggestedFolder;
        TagsBox.Text = string.Join(", ", request.SuggestedTags);

        ScopeBox.ItemsSource = _scopes;
        ScopeBox.SelectedItem = _scopes.FirstOrDefault(s => s.ConnectionId == request.DefaultConnectionId) ?? _scopes.FirstOrDefault();

        LibraryBox.ItemsSource = _libraries;
        LibraryBox.SelectedIndex = 0;
        LibraryPanel.Visibility = _libraries.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

        Loaded += (_, _) =>
        {
            TitleBox.Focus();
            TitleBox.SelectAll();
        };
    }

    public SaveQueryResult? Result { get; private set; }

    private void OnTitleChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        SaveButton.IsEnabled = !string.IsNullOrWhiteSpace(TitleBox.Text);
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var title = TitleBox.Text.Trim();
        if (string.IsNullOrEmpty(title))
        {
            ErrorText.Text = Strings.SavedQueries_TitleRequired;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        var tags = SavedQueryClassifier.NormalizeTags(
            TagsBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var scope = ScopeBox.SelectedItem as SaveQueryScopeOption;
        var library = LibraryBox.SelectedItem as SaveQueryLibraryTarget;

        Result = new SaveQueryResult(
            Title: title,
            Description: DescriptionBox.Text.Trim(),
            Folder: SavedQueryClassifier.NormalizeFolder(FolderBox.Text),
            Tags: tags,
            ConnectionId: scope?.ConnectionId,
            TargetLibraryId: library?.LibraryId);
        DialogResult = true;
    }
}

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Resources;

namespace FireStudio.App.Shell;

public enum DocumentIcon
{
    None,
    Welcome,
    Sql,
    ScriptFile,
    QueryBuilder,
    Compare,
    Properties,
    Table,
    View,
    Procedure,
    Function,
    Package,
    Trigger,
    Generator,
    Domain,
    Exception,
    Role,
    Index,
}

// A document tab in the central area (welcome page, SQL editors, table views, ...).
public abstract partial class DocumentViewModel : PaneViewModel
{
    protected DocumentViewModel(string contentId, string title)
        : base(contentId, title)
    {
    }

    public virtual DocumentIcon Icon => DocumentIcon.None;

    public virtual bool HasUnsavedChanges => false;

    public virtual string? StatusCursorText => null;
    public virtual string? StatusFileFormatText => null;

    public virtual string? StatusQueryText => null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PinActionText))]
    public partial bool IsPinned { get; set; }

    public string PinActionText => IsPinned ? Strings.Tab_Unpin : Strings.Tab_Pin;

    public event EventHandler? CloseRequested;

    protected static string FormatCursorStatus(int line, int column, int selectionLength, int cursorCount = 1) =>
        cursorCount > 1
            ? string.Format(CultureInfo.CurrentCulture, Strings.Status_MultipleCursors, line, column, cursorCount)
            : selectionLength > 0
            ? string.Format(CultureInfo.CurrentCulture, Strings.Status_CursorSelection, line, column, selectionLength)
            : string.Format(CultureInfo.CurrentCulture, Strings.Status_Cursor, line, column);

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);
}

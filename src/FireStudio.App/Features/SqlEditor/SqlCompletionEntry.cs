using System.Windows.Media;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;

namespace FireStudio.App.Features.SqlEditor;

// One row of the completion list. The row's look is the theme's DataTemplate for this type
// (Theming/Controls/SqlEditor.xaml): the kind's icon, the name and the detail beside it.
public sealed class SqlCompletionEntry(SqlCompletionItem item, double priority) : ICompletionData
{
    public SqlCompletionItem Item { get; } = item;

    public string Text => Item.Text;

    public string Detail => Item.Detail;

    public SqlCompletionKind Kind => Item.Kind;

    public ImageSource? Image => null;

    public object Content => this;

    // A routine's signature can be longer than the row: shown in full beside the list.
    public object? Description => Item.Kind is SqlCompletionKind.Procedure or SqlCompletionKind.Function && Item.Detail.Length > 0
        ? Item.Detail
        : null;

    // Ties between equally good matches go to the item listed first.
    public double Priority { get; } = priority;

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs) =>
        textArea.Document.Replace(completionSegment, Item.InsertText);
}

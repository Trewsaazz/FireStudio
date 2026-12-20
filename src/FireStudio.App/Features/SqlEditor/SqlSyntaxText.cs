using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace FireStudio.App.Features.SqlEditor;

/// <summary>
/// Populates a <see cref="TextBlock"/>'s <see cref="TextBlock.Inlines"/> with Firebird SQL
/// syntax-highlighted <see cref="Run"/> segments using <see cref="SqlLexer"/> and the active theme's
/// syntax brush resources.
/// </summary>
public static class SqlSyntaxText
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text",
        typeof(string),
        typeof(SqlSyntaxText),
        new PropertyMetadata(string.Empty, OnTextChanged));

    public static string GetText(DependencyObject element) => (string)element.GetValue(TextProperty);

    public static void SetText(DependencyObject element, string value) => element.SetValue(TextProperty, value);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block)
            return;

        block.Inlines.Clear();
        var sql = e.NewValue as string;
        if (string.IsNullOrEmpty(sql))
            return;

        var tokens = SqlLexer.Tokenize(sql);
        var pos = 0;
        foreach (var token in tokens)
        {
            if (token.Start > pos)
                block.Inlines.Add(new Run(sql[pos..token.Start]));

            var run = new Run(sql.Substring(token.Start, token.Length));
            if (BrushKeyFor(token.Kind) is { } key)
                run.SetResourceReference(TextElement.ForegroundProperty, key);
            block.Inlines.Add(run);
            pos = token.End;
        }

        if (pos < sql.Length)
            block.Inlines.Add(new Run(sql[pos..]));
    }

    private static string? BrushKeyFor(SqlTokenKind kind) => kind switch
    {
        SqlTokenKind.Keyword => "Brush.Syntax.Keyword",
        SqlTokenKind.Type or SqlTokenKind.BuiltIn => "Brush.Syntax.Type",
        SqlTokenKind.Function => "Brush.Syntax.Function",
        SqlTokenKind.String => "Brush.Syntax.String",
        SqlTokenKind.Number => "Brush.Syntax.Number",
        SqlTokenKind.Comment => "Brush.Syntax.Comment",
        SqlTokenKind.Parameter => "Brush.Syntax.Parameter",
        SqlTokenKind.Operator => "Brush.Syntax.Operator",
        _ => null,
    };
}

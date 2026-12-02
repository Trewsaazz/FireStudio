using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Resources;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Features.TableData;

// A data grid column header (docs/theme.md, section 10): an icon for the column's kind of data,
// its name, a key icon on primary key columns, a link icon on foreign key columns, and the full
// type in the tooltip.
public static class ColumnHeader
{
    // The Icons.xaml key for a kind of data, or null for none.
    public static string? IconFor(ResultColumnKind kind) => kind switch
    {
        ResultColumnKind.Integer or ResultColumnKind.Decimal or ResultColumnKind.Float => "Icon.Hash",
        ResultColumnKind.Text => "Icon.Type",
        ResultColumnKind.Date => "Icon.Calendar",
        ResultColumnKind.Time => "Icon.Clock",
        ResultColumnKind.Timestamp => "Icon.CalendarClock",
        ResultColumnKind.Boolean => "Icon.ToggleLeft",
        ResultColumnKind.Binary => "Icon.Binary",
        _ => null,
    };

    // "INTEGER NOT NULL · Primary key", "INTEGER · Foreign key".
    public static string ToolTipFor(ResultColumn column, bool isPrimaryKey, bool isForeignKey = false)
    {
        var text = column.IsNullable ? column.TypeName : $"{column.TypeName} NOT NULL";
        if (isPrimaryKey)
            text = string.Format(CultureInfo.CurrentCulture, Strings.TableData_ColumnToolTipKey, text, Strings.TableData_PrimaryKey);
        if (isForeignKey)
            text = string.Format(CultureInfo.CurrentCulture, Strings.TableData_ColumnToolTipKey, text, Strings.TableData_ForeignKey);
        return text;
    }

    public static FrameworkElement Create(ResultColumn column, bool isPrimaryKey, bool isForeignKey = false)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, ToolTip = ToolTipFor(column, isPrimaryKey, isForeignKey) };

        if (IconFor(column.Kind) is { } icon)
            header.Children.Add(Glyph(icon, "Brush.Text.Muted", new Thickness(0, 0, 6, 0)));

        header.Children.Add(new TextBlock { Text = column.Name, VerticalAlignment = VerticalAlignment.Center });

        if (isPrimaryKey)
            header.Children.Add(Glyph("Icon.KeyRound", "Brush.Accent.Text", new Thickness(6, 0, 0, 0)));
        if (isForeignKey)
            header.Children.Add(Glyph("Icon.Link", "Brush.Text.Muted", new Thickness(6, 0, 0, 0)));

        return header;
    }

    private static Icon Glyph(string iconKey, string brushKey, Thickness margin)
    {
        var icon = new Icon { Size = 14, Margin = margin, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(Icon.GlyphProperty, iconKey);
        icon.SetResourceReference(Icon.ForegroundProperty, brushKey);
        return icon;
    }
}

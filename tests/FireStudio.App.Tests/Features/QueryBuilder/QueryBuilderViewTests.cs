using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Connections;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.QueryBuilder;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;
using static FireStudio.App.Tests.Features.QueryBuilder.QueryModelTests;

namespace FireStudio.App.Tests.Features.QueryBuilder;

// Builds the real query builder tab in each theme with three joined tables (one join left outer),
// ticked columns, an aggregate and a criterion. Fails on binding errors; the images go to
// gallery/<theme>-query-builder.png for review.
public sealed class QueryBuilderViewTests
{
    private static QueryBuilderViewModel Builder(out ActiveConnection connection)
    {
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        connection = connections.Add(new FakeSession("C:/data/shop.fdb")
        {
            Outline = new SchemaOutline
            {
                Relations = [Customers, Orders, Lines, Relation("CUSTOMER_TOTALS", ["CUSTOMER_ID", "TOTAL"], view: true)],
                Routines = [],
                Packages = [],
                ForeignKeys = Keys,
            },
        });
        var builder = new QueryBuilderViewModel(connections, connection, "shop.fdb", 1);
        builder.LoadTablesAsync().GetAwaiter().GetResult(); // The fake completes synchronously.
        return builder;
    }

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void QueryBuilder_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var builder = Builder(out _);
        var customers = builder.AddTableAsync("CUSTOMERS", 24, 24).GetAwaiter().GetResult()!;
        var orders = builder.AddTableAsync("ORDERS", 340, 90).GetAwaiter().GetResult()!;
        builder.AddTableAsync("ORDER_LINES", 660, 40).GetAwaiter().GetResult();
        builder.Model.SetKind(builder.Model.Joins[0], QueryJoinKind.Left);
        customers.Column("NAME")!.IsSelected = true;
        orders.Column("AMOUNT")!.IsSelected = true;
        builder.Model.Columns[1].Aggregate = QueryAggregate.Sum;
        builder.Model.Columns[1].OutputName = "total";
        builder.Model.Columns[0].Criteria = "like 'A%'";
        builder.Model.Columns[0].Sort = QuerySort.Ascending;

        var view = new QueryBuilderView { Width = 1280, Height = 820 };
        var border = Host(view, theme);
        view.DataContext = builder;

        ControlGalleryTests.Save(border, $"{theme}-query-builder.png");

        // The lower tabs are a framed card under a splitter with a visible grip, and the table list has a
        // grip beside it (docs/theme.md, section 9).
        PaneAssert.IsFramedCard((Border)view.FindName("BottomPane"));
        PaneAssert.HasAVisibleGrip((GridSplitter)view.FindName("BottomSplitter"));
        PaneAssert.HasAVisibleGrip((GridSplitter)view.FindName("ListSplitter"), rows: false);
        PaneAssert.IsInside((Border)view.FindName("BottomPane"), (Grid)((Border)view.FindName("BottomPane")).Parent, left: 0, right: 0, bottom: 12);

        Assert.Empty(errors.Messages);
        Assert.Equal(builder.Sql, ((FireStudio.App.Features.SqlEditor.SqlTextEditor)view.FindName("SqlPreview")).Text);
        Assert.Equal(4, ((ListBox)view.FindName("TableList")).Items.Count);
        Assert.True(((Grid)view.FindName("CanvasArea")).Width >= 660 + QueryCanvas.CardWidth);
    });

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void AnEmptyBuilder_ShowsItsHints(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var view = new QueryBuilderView { Width = 1000, Height = 640 };
        var border = Host(view, theme);
        view.DataContext = Builder(out _);

        ControlGalleryTests.Save(border, $"{theme}-query-builder-empty.png");

        Assert.Empty(errors.Messages);
        Assert.Equal(Visibility.Visible, ((TextBlock)view.FindName("EmptyHint")).Visibility);
        Assert.Equal(Visibility.Visible, ((TextBlock)view.FindName("NoColumnsHint")).Visibility);
    });

    [Fact]
    public void TheJoinMenu_TicksTheKind_AndItsCommandsChangeIt() => Sta.Run(() =>
    {
        var builder = Builder(out _);
        builder.AddTableAsync("CUSTOMERS").GetAwaiter().GetResult();
        builder.AddTableAsync("CUSTOMER_TOTALS").GetAwaiter().GetResult();
        builder.AddTableAsync("ORDERS").GetAwaiter().GetResult();
        var join = builder.Model.Joins[0];

        var menu = QueryBuilderView.JoinMenu(builder, join);
        var items = menu.Items.OfType<MenuItem>().ToList();

        Assert.Equal(5, items.Count);
        Assert.True(items[0].IsChecked);
        Assert.Equal("_Left join: every row of ORDERS", items[1].Header);
        items[2].Command.Execute(items[2].CommandParameter);
        Assert.Equal(QueryJoinKind.Right, join.Kind);
        items[4].Command.Execute(items[4].CommandParameter);
        Assert.Empty(builder.Model.Joins);
    });

    [Fact]
    public void ExplorerTablesAndViews_CarryTheirDatabaseWhenDragged() => Sta.Run(() =>
    {
        var builder = Builder(out var connection);
        var database = new DatabaseNodeViewModel(null, connection);
        var table = new ObjectNode(database, new DatabaseObjectInfo
        {
            Type = DatabaseObjectType.Table, Name = "ORDERS", Parent = "", Description = "", Flags = [],
        });
        var trigger = new ObjectNode(database, new DatabaseObjectInfo
        {
            Type = DatabaseObjectType.Trigger, Name = "T", Parent = "", Description = "", Flags = [],
        });

        var drag = DatabaseObjectDrag.From(ExplorerView.DragData(table)!);

        Assert.Equal(new DatabaseObjectDrag(connection, "ORDERS"), drag);
        Assert.Null(DatabaseObjectDrag.From(ExplorerView.DragData(trigger)!));
        Assert.Same(connection, builder.Connection);
    });

    private static Border Host(FrameworkElement view, AppTheme theme)
    {
        var border = new Border { Child = view };
        border.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        border.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Font.UI");
        border.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "FontSize.Body");
        border.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text.Primary");
        ControlGalleryTests.ApplyTheme(border.Resources, theme);
        return border;
    }
}

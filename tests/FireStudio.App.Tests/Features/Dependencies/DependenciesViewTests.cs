using System.Windows.Controls;
using FireStudio.App.Connections;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.Dependencies;

// Builds the real dependencies panel in each theme, showing a table with entries of every kind.
// Fails on binding errors; the images go to gallery/<theme>-dependencies.png for review.
public sealed class DependenciesViewTests
{
    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void Dependencies_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var session = new FakeSession();
        var connection = connections.Add(session);
        session.Dependencies[(DatabaseObjectType.Table, "ORDERS")] = new DependencyList
        {
            Uses =
            [
                Info(DatabaseObjectType.Table, "COUNTRY", DependencyKind.ForeignKey, "FK_ORDERS_COUNTRY", parts: ["CODE"]),
                Info(DatabaseObjectType.Domain, "D_MONEY", DependencyKind.Column, "AMOUNT"),
                Info(DatabaseObjectType.Generator, "SEQ_ORDERS", DependencyKind.CheckConstraint, "CHK_ID"),
                Info(DatabaseObjectType.Function, "F_TAX", DependencyKind.ComputedColumn, "TAX"),
            ],
            UsedBy =
            [
                Info(DatabaseObjectType.View, "V_ORDERS", DependencyKind.Reference, parts: ["AMOUNT", "ID"]),
                Info(DatabaseObjectType.Trigger, "ORDERS_BI", DependencyKind.Trigger, parent: "ORDERS"),
                Info(DatabaseObjectType.Index, "IX_ORDERS_EXPR", DependencyKind.Index, parent: "ORDERS", parts: ["AMOUNT"]),
                Info(DatabaseObjectType.Procedure, "P_TOTAL", DependencyKind.Reference, parts: ["AMOUNT"]),
                Info(DatabaseObjectType.Package, "PK_UTIL", DependencyKind.Reference, parts: ["F_COUNT"]),
            ],
        };
        var panel = new DependenciesViewModel(connections);
        panel.ShowAsync(new DependencySubject(connection, "employee.fdb", DatabaseObjectType.Table, "ORDERS", string.Empty))
            .GetAwaiter().GetResult(); // The fake completes synchronously.

        var view = new DependenciesView { Width = 900, Height = 260 };
        var border = new Border { Child = view };
        border.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        border.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Font.UI");
        border.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "FontSize.Body");
        border.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text.Primary");
        ControlGalleryTests.ApplyTheme(border.Resources, theme);
        view.DataContext = panel;

        ControlGalleryTests.Save(border, $"{theme}-dependencies.png");

        Assert.Empty(errors.Messages);
    });

    private static DependencyInfo Info(
        DatabaseObjectType type, string name, DependencyKind kind, string via = "", string parent = "", string[]? parts = null) => new()
    {
        Type = type, Name = name, Parent = parent, Kind = kind, Via = via, Parts = parts ?? [],
    };
}

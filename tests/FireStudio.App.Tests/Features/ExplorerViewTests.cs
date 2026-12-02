using System.Windows;
using FireStudio.App.Connections;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features;

// Builds the real explorer view over a fake database with every object type open, in each theme.
// Fails on binding errors; the images go to gallery/<theme>-explorer.png for review.
public sealed class ExplorerViewTests : IDisposable
{
    private readonly TempSavedConnections _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void Explorer_RendersEveryObjectTypeWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var explorer = new ExplorerViewModel(connections, _temp.Saved,
            TestData.Coordinator(new FakeDialogService(), connections, _temp.Saved));
        var session = new FakeSession()
            .WithObjects(DatabaseObjectType.Table, "COUNTRY", "EMPLOYEE")
            .WithObjects(DatabaseObjectType.View, "PHONE_LIST")
            .WithObjects(DatabaseObjectType.Procedure, "ADD_EMP_PROJ")
            .WithObjects(DatabaseObjectType.Trigger, "SET_EMP_NO")
            .WithObjects(DatabaseObjectType.Generator, "EMP_NO_GEN")
            .WithObjects(DatabaseObjectType.Index, "NAMEX");
        connections.Add(session);
        var database = Assert.Single(explorer.Databases);
        foreach (var folder in database.Children.OfType<ObjectFolderNode>().Where(f => f.Type is
                     DatabaseObjectType.Table or DatabaseObjectType.View or DatabaseObjectType.Procedure
                     or DatabaseObjectType.Trigger or DatabaseObjectType.Generator or DatabaseObjectType.Index))
        {
            folder.IsExpanded = true;
        }

        var view = new ExplorerView { DataContext = explorer, Width = 320, Height = 560 };
        var panel = new System.Windows.Controls.Border { Child = view, Padding = new Thickness(4) };
        panel.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Brush.Surface.Panel");
        panel.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Font.UI");
        panel.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "FontSize.Body");
        panel.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text.Primary");
        ControlGalleryTests.ApplyTheme(panel.Resources, theme);

        // The view's item style is BasedOn the theme's TreeViewItem style, resolved when the view
        // is built. The app has the theme in its resources by then; this test only adds it now, so
        // rebase the style on it to render what the app shows.
        var tree = (System.Windows.Controls.TreeView)view.FindName("Tree");
        var rebased = new Style(typeof(System.Windows.Controls.TreeViewItem), (Style)panel.FindResource(typeof(System.Windows.Controls.TreeViewItem)));
        foreach (var setter in tree.ItemContainerStyle.Setters)
            rebased.Setters.Add(setter);
        tree.ItemContainerStyle = rebased;

        ControlGalleryTests.Save(panel, $"{theme}-explorer.png");

        Assert.Empty(errors.Messages);
    });
}

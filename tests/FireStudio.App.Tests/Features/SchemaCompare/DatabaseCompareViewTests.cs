using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Connections;
using FireStudio.App.Features.SchemaCompare;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SchemaCompare;

public sealed class DatabaseCompareViewTests
{
    [Theory]
    [InlineData(AppTheme.Merlot)]
    [InlineData(AppTheme.Linen)]
    public void View_UsesThemedPanesAndSplitters_AndSyncsScriptEditor(AppTheme theme) => Sta.Run(() =>
    {
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var srcSession = new FakeSession("C:/data/source.fdb");
        var tgtSession = new FakeSession("C:/data/target.fdb");
        srcSession.Another = new FakeSession(srcSession.Settings.Database);
        srcSession.Another.Objects[DatabaseObjectType.Generator] = [new() { Type = DatabaseObjectType.Generator, Name = "G_UI" }];
        srcSession.Another.Definitions["G_UI"] = new GeneratorDefinition { Name = "G_UI", InitialValue = 1, Increment = 1 };

        var src = connections.Add(srcSession, null);
        var tgt = connections.Add(tgtSession, null);
        using var vm = new DatabaseCompareViewModel(connections, new FakeDialogService(), 1, src, tgt);
        vm.CompareCommand.ExecuteAsync(null).GetAwaiter().GetResult();

        var view = new DatabaseCompareView { DataContext = vm };
        var host = new Border
        {
            Width = 1000,
            Height = 700,
            Child = view,
        };
        host.Resources.MergedDictionaries.Add(ThemePalettes.Load(theme));
        host.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/FireStudio;component/Theming/Theme.xaml", UriKind.Relative) });

        host.Measure(new Size(1000, 700));
        host.Arrange(new Rect(0, 0, 1000, 700));
        host.UpdateLayout();

        PaneAssert.IsFramedCard((Border)view.FindName("ObjectsPane"));
        PaneAssert.IsFramedCard((Border)view.FindName("DetailPane"));
        PaneAssert.IsFramedCard((Border)view.FindName("ScriptPane"));
        PaneAssert.HasAVisibleGrip((GridSplitter)view.FindName("DetailSplitter"), rows: false);
        PaneAssert.HasAVisibleGrip((GridSplitter)view.FindName("ScriptSplitter"), rows: true);

        var editor = (SqlTextEditor)view.FindName("SyncScriptEditor");
        Assert.Contains("G_UI", editor.Text);
    });
}

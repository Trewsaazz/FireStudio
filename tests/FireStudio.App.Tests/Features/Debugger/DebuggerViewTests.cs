using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.Debugger;

// The views of the debugger built for real in every theme: binding errors fail the test, the images go to gallery/.
public class DebuggerViewTests
{
    private const string Body = "declare variable n integer;\nbegin\n    n = x + 1;\n    y = n * 2;\n    suspend;\nend";

    private static ProcedureEditorViewModel Editor()
    {
        var session = new FakeSession();
        session.Definitions["CALC"] = new ProcedureDefinition
        {
            Name = "CALC", Description = string.Empty,
            Inputs = [new ProcedureParameter { Name = "X", DataType = "INTEGER" }],
            Outputs = [new ProcedureParameter { Name = "Y", DataType = "INTEGER" }],
            Source = Body, EngineName = string.Empty, Entrypoint = string.Empty, SqlSecurity = string.Empty,
        };
        var editor = new ProcedureEditorViewModel(new ActiveConnection(session, null), "employee.fdb", "CALC");
        editor.LoadAsync().GetAwaiter().GetResult();
        return editor;
    }

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void Panel_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var settings = new SettingsStore(Path.Combine(Path.GetTempPath(), $"firestudio-tests-{Guid.NewGuid():N}.json"), NullLogger<SettingsStore>.Instance);
        var panel = new DebuggerViewModel(new DebuggerService(), new FakeDialogService(), new BreakpointStore(null), settings);
        panel.Variables.Add(new VariableRow("X", "INTEGER", "41", Changed: false, VariableRole.Input));
        panel.Variables.Add(new VariableRow("N", "INTEGER", "42", Changed: true, VariableRole.Local));
        panel.CallStack.Add(new StackRow(1, "LEAF", 3, IsCurrent: true));
        panel.CallStack.Add(new StackRow(0, "CALC", 4, IsCurrent: false));
        panel.Log.Add("Handled error at line 4");
        panel.Results.Add("Y = 84");

        var view = new DebuggerView { Width = 700, Height = 260, DataContext = panel };
        var border = new Border { Child = view };
        border.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        border.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Font.UI");
        border.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "FontSize.Body");
        border.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text.Primary");
        ControlGalleryTests.ApplyTheme(border.Resources, theme);

        ControlGalleryTests.Save(border, $"{theme}-debug-panel.png");

        var header = Assert.IsType<TextBlock>(Find<Expander>(view).Header);
        Assert.NotNull(VisualTreeHelper.GetParent(header));
        Assert.Equal(((SolidColorBrush)header.FindResource("Brush.Text.Secondary")).Color,
            Assert.IsType<SolidColorBrush>(header.Foreground).Color);

        Assert.Empty(errors.Messages);
    });

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void LaunchDialog_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var target = DebugTarget.FromProcedure(new ProcedureDefinition
        {
            Name = "CALC", Description = string.Empty,
            Inputs = [new ProcedureParameter { Name = "X", DataType = "INTEGER", DefaultValue = "7" }, new ProcedureParameter { Name = "NOTE", DataType = "VARCHAR(20)" }],
            Outputs = [new ProcedureParameter { Name = "Y", DataType = "INTEGER" }],
            Source = "begin\n    in autonomous transaction do insert into log values (:x);\n    y = x;\n    suspend;\nend",
            EngineName = string.Empty, Entrypoint = string.Empty, SqlSecurity = string.Empty,
        });
        var launch = new DebugLaunchViewModel(target, differsFromDatabase: true, isProduction: true);
        var dialog = new DebugLaunchDialog(launch) { ShowActivated = false, Left = -10000, Top = -10000 };
        ControlGalleryTests.ApplyTheme(dialog.Resources, theme);
        try
        {
            dialog.Show();
            dialog.UpdateLayout();
            Assert.Equal(2, launch.Inputs.Count);
            Assert.NotEmpty(launch.Findings);
            Assert.NotNull(launch.Banner);
        }
        finally
        {
            dialog.Close();
        }

        Assert.Empty(errors.Messages);
    });

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void RoutineEditor_ShowsTheBreakpointMargin_AndMarksTheCurrentStatement(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var editor = Editor();
        var lineStart = Body.IndexOf("n = x + 1", StringComparison.Ordinal);
        editor.BreakpointLines = [3];
        editor.Presentation = new DebugPresentation(new TextSpan(lineStart, lineStart + "n = x + 1;".Length), []);

        var view = new ObjectEditorView { Width = 900, Height = 620, DataContext = editor };
        var border = new Border { Child = view };
        border.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        border.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Font.UI");
        border.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "FontSize.Body");
        border.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text.Primary");
        ControlGalleryTests.ApplyTheme(border.Resources, theme);

        ControlGalleryTests.Save(border, $"{theme}-editor-procedure-debug.png");

        var text = Find<SqlTextEditor>(view);
        Assert.True(text.ShowBreakpoints);
        Assert.Equal([3], text.BreakpointLines);
        Assert.False(editor.CanEditBody); // read-only while a run is paused in it

        editor.Presentation = null;
        Assert.True(editor.CanEditBody);
        Assert.Empty(errors.Messages);
    });

    [Fact]
    public void ClickingTheMargin_TogglesABreakpoint_OnTheStatementBelow() => Sta.Run(() =>
    {
        var editor = Editor();
        var view = new ObjectEditorView { Width = 900, Height = 620, DataContext = editor };
        var border = new Border { Child = view };
        ControlGalleryTests.ApplyTheme(border.Resources, AppTheme.Linen);
        ControlGalleryTests.Save(border, "debug-margin-toggle.png");

        // Line 1 holds only the declaration: the breakpoint lands on the first statement (line 3).
        Find<BreakpointMargin>(view).Toggle(1);

        Assert.Equal([3], editor.BreakpointLines);
    });

    [Fact]
    public void TriggerEditor_ShowsTheBreakpointMargin_AndIsReadOnlyWhileMarked() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var session = new FakeSession();
        session.Definitions["ORDERS_BI"] = new TriggerDefinition
        {
            Name = "ORDERS_BI", Description = string.Empty, Kind = TriggerKind.Dml, Table = "ORDERS", Timing = TriggerTiming.Before, OnInsert = true,
            DatabaseEvent = string.Empty, DdlEvents = string.Empty, Active = true, Position = 0,
            Source = "begin\n  new.total = 1;\nend", EngineName = string.Empty, Entrypoint = string.Empty, SqlSecurity = string.Empty,
        };
        var editor = new TriggerEditorViewModel(new ActiveConnection(session, null), "employee.fdb", "ORDERS_BI");
        editor.LoadAsync().GetAwaiter().GetResult();
        editor.BreakpointLines = [2];
        var view = new ObjectEditorView { Width = 900, Height = 620, DataContext = editor };
        var border = new Border { Child = view };
        ControlGalleryTests.ApplyTheme(border.Resources, AppTheme.Linen);
        ControlGalleryTests.Save(border, "Linen-editor-trigger-debug.png");

        Assert.True(Find<SqlTextEditor>(view).ShowBreakpoints);
        Assert.Equal([2], Find<SqlTextEditor>(view).BreakpointLines);
        Assert.Equal("TRIGGER:ORDERS_BI", editor.RoutineKey);
        Assert.True(editor.CanEditDefinition);
        editor.Presentation = new DebugPresentation(null, []);
        Assert.False(editor.CanEditDefinition);
        Assert.Empty(errors.Messages);
    });

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void PsqlSourceView_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var session = new FakeSession();
        session.Definitions["PKG_MATH"] = new PackageDefinition
        {
            Name = "PKG_MATH",
            Description = string.Empty,
            HeaderSource = "begin\n  function triple (n integer) returns integer;\nend",
            BodySource = "begin\n  function triple (n integer) returns integer as\n  begin\n    return n * 3;\n  end\nend",
            ValidBody = true,
            SqlSecurity = string.Empty,
            Routines = [new PackageRoutineInfo { Kind = OutlineRoutineKind.Function, Name = "TRIPLE", IsPrivate = false, Selectable = false, EngineName = string.Empty, Entrypoint = string.Empty }],
        };
        session.Definitions["PKG_MATH.TRIPLE"] = new FunctionDefinition
        {
            Name = "TRIPLE",
            Package = "PKG_MATH",
            Description = string.Empty,
            Inputs = [new ProcedureParameter { Name = "N", DataType = "INTEGER", DefaultValue = string.Empty }],
            ReturnType = "INTEGER",
            Source = string.Empty,
            EngineName = string.Empty,
            Entrypoint = string.Empty,
            ModuleName = string.Empty,
            SqlSecurity = string.Empty,
        };
        var viewer = new PsqlSourceDocumentViewModel(new ActiveConnection(session, null), "employee.fdb", DatabaseObjectType.Package, "PKG_MATH");
        viewer.LoadAsync().GetAwaiter().GetResult();
        var view = new PsqlSourceView { Width = 700, Height = 360, DataContext = viewer };
        var border = new Border { Child = view };
        border.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        border.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Font.UI");
        border.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "FontSize.Body");
        border.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text.Primary");
        ControlGalleryTests.ApplyTheme(border.Resources, theme);
        view.Measure(new Size(700, 360));
        view.Arrange(new Rect(0, 0, 700, 360));
        view.UpdateLayout();

        Assert.True(Find<SqlTextEditor>(view).IsReadOnly);
        Assert.True(Find<SqlTextEditor>(view).ShowBreakpoints);
        Assert.Empty(errors.Messages);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyUdfViewer_ShowsDeclarationOrLibraryDetails(bool extractionFails)
    {
        const string declaration = "DECLARE EXTERNAL FUNCTION BIN_XOR\nINTEGER, INTEGER\nRETURNS INTEGER BY VALUE\nENTRY_POINT 'IB_UDF_bin_xor' MODULE_NAME 'ib_udf';";
        using var session = new FakeSession
        {
            ExtractMetadata = _ => extractionFails ? Task.FromException<string>(new IOException("Extraction failed"))
                : Task.FromResult("CREATE TABLE OTHER_TABLE (ID INTEGER);\n" + declaration),
        };
        session.Definitions["BIN_XOR"] = new FunctionDefinition
        {
            Name = "BIN_XOR", Inputs = [new ProcedureParameter { Name = "", DataType = "INTEGER" },
                new ProcedureParameter { Name = "", DataType = "INTEGER" }],
            ReturnType = "INTEGER", Source = "", Legacy = true, Entrypoint = "IB_UDF_bin_xor", ModuleName = "ib_udf",
        };
        var viewer = new PsqlSourceDocumentViewModel(new ActiveConnection(session, null), "example.fdb", DatabaseObjectType.Function, "BIN_XOR");
        await viewer.LoadAsync();

        Assert.Equal("BIN_XOR(INTEGER, INTEGER) -> INTEGER", viewer.SignatureSummary);
        Assert.Contains("IB_UDF_bin_xor", viewer.Body);
        Assert.Contains("ib_udf", viewer.Body);
        Assert.Null(viewer.DebugTarget);
        Assert.Empty(viewer.DebugBody);
        Assert.False(viewer.CanSetBreakpoints);
        if (extractionFails)
            Assert.Equal("Extraction failed", viewer.ErrorMessage);
        else
        {
            Assert.Null(viewer.ErrorMessage);
            Assert.Contains(declaration, viewer.Body);
            Assert.DoesNotContain("OTHER_TABLE", viewer.Body);
        }

        Sta.Run(() =>
        {
            var view = new PsqlSourceView { DataContext = viewer };
            var editor = Assert.IsType<SqlTextEditor>(view.FindName("SourceEditor"));
            Assert.Equal(viewer.Body, editor.Text);
            Assert.True(editor.IsReadOnly);
            Assert.False(editor.ShowBreakpoints);
        });
    }

    private static T Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found || (found = FindOrDefault<T>(child)!) is not null)
                return found;
        }
        throw new InvalidOperationException($"No {typeof(T).Name} in the view.");
    }

    private static T? FindOrDefault<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found)
                return found;
            if (FindOrDefault<T>(child) is { } deeper)
                return deeper;
        }
        return null;
    }
}

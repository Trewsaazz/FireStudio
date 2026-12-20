using System.Windows;
using System.Windows.Input;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class SqlParameterInfoTests
{
    private static OutlineItem Param(string name, string type = "INTEGER") => new() { Name = name, DataType = type };

    private static SchemaOutline SampleOutline() => new()
    {
        Relations = [],
        Routines =
        [
            new()
            {
                Kind = OutlineRoutineKind.Function,
                Package = "",
                Name = "GET_NOW",
                IsSystem = false,
                Inputs = [],
                Outputs = [],
                ReturnType = "TIMESTAMP",
            },
            new()
            {
                Kind = OutlineRoutineKind.Function,
                Package = "",
                Name = "CALC_TAX",
                IsSystem = false,
                Inputs = [Param("AMOUNT", "NUMERIC(15,2)"), Param("RATE", "NUMERIC(5,2)"), Param("ROUND_UP", "BOOLEAN")],
                Outputs = [],
                ReturnType = "NUMERIC(15,2)",
            },
            new()
            {
                Kind = OutlineRoutineKind.Function,
                Package = "",
                Name = "ADD_ONE",
                IsSystem = false,
                Inputs = [Param("X", "INTEGER")],
                Outputs = [],
                ReturnType = "INTEGER",
            },
            new()
            {
                Kind = OutlineRoutineKind.Procedure,
                Package = "",
                Name = "SAME_NAME",
                Selectable = true,
                IsSystem = false,
                Inputs = [Param("P_ID", "INTEGER"), Param("P_NAME", "VARCHAR(40)")],
                Outputs = [Param("OUT_TOTAL", "NUMERIC(15,2)")],
                ReturnType = "",
            },
            new()
            {
                Kind = OutlineRoutineKind.Function,
                Package = "",
                Name = "SAME_NAME",
                IsSystem = false,
                Inputs = [Param("X", "BIGINT")],
                Outputs = [],
                ReturnType = "BIGINT",
            },
            new()
            {
                Kind = OutlineRoutineKind.Procedure,
                Package = "PKG_BILLING",
                Name = "CALC_TOTAL",
                Selectable = false,
                IsSystem = false,
                Inputs = [Param("INVOICE_ID", "INTEGER"), Param("INCLUDE_TAX", "BOOLEAN")],
                Outputs = [Param("TOTAL", "NUMERIC(15,2)")],
                ReturnType = "",
            },
            new()
            {
                Kind = OutlineRoutineKind.Function,
                Package = "MyPkg",
                Name = "CalcTax",
                IsSystem = false,
                Inputs = [Param("Amount", "NUMERIC(15,2)"), Param("Region", "VARCHAR(10)")],
                Outputs = [],
                ReturnType = "NUMERIC(15,2)",
            },
        ],
        Packages =
        [
            new() { Name = "PKG_BILLING", IsSystem = false },
            new() { Name = "MyPkg", IsSystem = false },
        ],
        ForeignKeys = [],
    };

    private static SqlParameterInfoResult? ResolveAt(string marked, SchemaOutline? outline = null)
    {
        var caret = marked.IndexOf('|', StringComparison.Ordinal);
        Assert.True(caret >= 0);
        return SqlParameterInfo.Resolve(marked.Remove(caret, 1), caret, outline ?? SampleOutline());
    }

    [Theory]
    [InlineData("SELECT calc_tax(|", 0)]
    [InlineData("SELECT calc_tax(100, |", 1)]
    [InlineData("SELECT calc_tax(100, 0.21, |", 2)]
    [InlineData("SELECT calc_tax(100, 0.21, true, |", -1)]
    public void Resolve_TracksActiveParameterByCommaCount(string marked, int expectedIndex)
    {
        var result = ResolveAt(marked);

        Assert.NotNull(result);
        Assert.Equal("CALC_TAX", result.Routine.Name);
        Assert.Equal(expectedIndex, result.ActiveParameterIndex);
    }

    [Fact]
    public void Resolve_ZeroArgRoutine_ReturnsActiveIndexMinusOne()
    {
        var result = ResolveAt("SELECT get_now(|)");

        Assert.NotNull(result);
        Assert.Equal("GET_NOW", result.Routine.Name);
        Assert.Equal(-1, result.ActiveParameterIndex);
    }

    [Fact]
    public void Resolve_PackageAndQuotedRoutines_MatchCorrectly()
    {
        var pkg = ResolveAt("EXECUTE PROCEDURE pkg_billing.calc_total(42, |");
        Assert.NotNull(pkg);
        Assert.Equal("PKG_BILLING", pkg.PackageName);
        Assert.Equal("CALC_TOTAL", pkg.Routine.Name);
        Assert.Equal(1, pkg.ActiveParameterIndex);

        var quoted = ResolveAt("SELECT \"MyPkg\".\"CalcTax\"(10, |");
        Assert.NotNull(quoted);
        Assert.Equal("MyPkg", quoted.PackageName);
        Assert.Equal("CalcTax", quoted.Routine.Name);
        Assert.Equal(1, quoted.ActiveParameterIndex);
    }

    [Fact]
    public void Resolve_NestedCallsAndGroupingParens_ResolveInnermostRoutine()
    {
        var inner = ResolveAt("SELECT calc_tax(10, add_one(|), true)");
        Assert.NotNull(inner);
        Assert.Equal("ADD_ONE", inner.Routine.Name);
        Assert.Equal(0, inner.ActiveParameterIndex);

        var outerAfterInner = ResolveAt("SELECT calc_tax(10, add_one(5), |");
        Assert.NotNull(outerAfterInner);
        Assert.Equal("CALC_TAX", outerAfterInner.Routine.Name);
        Assert.Equal(2, outerAfterInner.ActiveParameterIndex);

        var grouped = ResolveAt("SELECT calc_tax((1 + 2|), 0.2)");
        Assert.NotNull(grouped);
        Assert.Equal("CALC_TAX", grouped.Routine.Name);
        Assert.Equal(0, grouped.ActiveParameterIndex);
    }

    [Fact]
    public void Resolve_IgnoresCommasAndParensInStringsAndComments()
    {
        var withString = ResolveAt("SELECT same_name('a,b)', |");
        Assert.NotNull(withString);
        Assert.Equal("SAME_NAME", withString.Routine.Name);

        var withComment = ResolveAt("SELECT calc_tax(10 /* , ) */, |");
        Assert.NotNull(withComment);
        Assert.Equal(1, withComment.ActiveParameterIndex);

        Assert.Null(ResolveAt("SELECT calc_tax(10, /* inside | comment */ 20)"));
        Assert.Null(ResolveAt("SELECT calc_tax('inside, | string')"));
        Assert.Null(ResolveAt("SELECT calc_tax(10, 0.2, true)|"));
    }

    [Theory]
    [InlineData("CREATE PROCEDURE calc_tax(amount |")]
    [InlineData("CREATE OR ALTER PROCEDURE calc_tax(amount |")]
    [InlineData("RECREATE FUNCTION calc_tax(amount |")]
    [InlineData("DECLARE FUNCTION calc_tax(amount |")]
    public void Resolve_DoesNotTriggerInsideRoutineDeclaration(string marked)
    {
        Assert.Null(ResolveAt(marked));
    }

    [Fact]
    public void Resolve_DisambiguatesProcedureVsFunctionByContext()
    {
        var procExec = ResolveAt("EXECUTE PROCEDURE same_name(1, |");
        Assert.NotNull(procExec);
        Assert.Equal(OutlineRoutineKind.Procedure, procExec.Routine.Kind);
        Assert.Equal(1, procExec.ActiveParameterIndex);

        var procFrom = ResolveAt("SELECT * FROM same_name(1, |");
        Assert.NotNull(procFrom);
        Assert.Equal(OutlineRoutineKind.Procedure, procFrom.Routine.Kind);

        var funcCall = ResolveAt("SELECT same_name(|) FROM rdb$database");
        Assert.NotNull(funcCall);
        Assert.Equal(OutlineRoutineKind.Function, funcCall.Routine.Kind);
    }

    [Fact]
    public void SqlParameterInfoModel_BuildsSegmentsWithActiveAndMutedFlags()
    {
        var result = ResolveAt("SELECT calc_tax(10, |");
        Assert.NotNull(result);

        var model = SqlParameterInfoModel.From(result);
        Assert.Equal("FUNCTION ", model.Segments[0].Text);
        Assert.True(model.Segments[0].IsMuted);
        Assert.Contains(model.Segments, s => s.IsActive && s.Text == "RATE NUMERIC(5,2)");
        Assert.DoesNotContain(model.Segments, s => s.IsActive && s.Text == "AMOUNT NUMERIC(15,2)");
        Assert.Contains(model.Segments, s => s.IsMuted && s.Text == " → NUMERIC(15,2)");
    }

    [Fact]
    public void Editor_ShowParameterInfoAsync_SetsActiveParameterInfoHeadless_AndAutoCloseParenTriggersIt() => Sta.Run(() =>
    {
        var outline = SampleOutline();
        var editor = new SqlTextEditor
        {
            CurrentOutline = () => outline,
            AutoCloseBrackets = true,
            SuggestAsYouType = true,
            Text = "SELECT calc_tax",
        };
        editor.CaretOffset = editor.Text.Length;

        // Simulate typing '(' with AutoCloseBrackets enabled: TextEntering handles '(' directly.
        var args = new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, editor.TextArea, "("))
        {
            RoutedEvent = TextCompositionManager.TextInputEvent,
        };
        editor.TextArea.RaiseEvent(args);

        Assert.Equal("SELECT calc_tax()", editor.Text);
        Assert.NotNull(editor.ActiveParameterInfo);
        Assert.Equal("CALC_TAX", editor.ActiveParameterInfo.Routine.Name);
        Assert.Equal(0, editor.ActiveParameterInfo.ActiveParameterIndex);
    });

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void Editor_ParameterInfoWindow_OpensUpdatesAndClosesWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var outline = SampleOutline();
        var editor = new SqlTextEditor
        {
            CurrentOutline = () => outline,
            Text = "SELECT calc_tax(10, )",
        };
        var window = new Window
        {
            Width = 600,
            Height = 400,
            Content = editor,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Left = -10000,
            Top = -10000,
        };
        new ThemeService(window.Resources).Apply(theme);

        try
        {
            window.Show();
            editor.CaretOffset = "SELECT calc_tax(10, ".Length;
            editor.ShowParameterInfoAsync(explicitly: true).GetAwaiter().GetResult();

            Assert.True(editor.IsParameterInfoOpen);
            Assert.NotNull(editor.ActiveParameterInfo);
            Assert.Equal(1, editor.ActiveParameterInfo.ActiveParameterIndex);

            // Moving caret back to first parameter updates active index in place.
            editor.CaretOffset = "SELECT calc_tax(1".Length;
            Assert.True(editor.IsParameterInfoOpen);
            Assert.Equal(0, editor.ActiveParameterInfo.ActiveParameterIndex);

            // Moving outside ')' closes the popup.
            editor.CaretOffset = editor.Text.Length;
            Assert.False(editor.IsParameterInfoOpen);
            Assert.Null(editor.ActiveParameterInfo);

            // Re-open and dismiss with Escape.
            editor.CaretOffset = "SELECT calc_tax(10, ".Length;
            editor.ShowParameterInfoAsync(explicitly: true).GetAwaiter().GetResult();
            Assert.True(editor.IsParameterInfoOpen);

            editor.CloseParameterInfo();
            Assert.False(editor.IsParameterInfoOpen);
        }
        finally
        {
            editor.CloseParameterInfo();
            window.Close();
        }
    });
}

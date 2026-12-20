using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Connections;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.SqlEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

/// <summary>
/// Visual editor for Firebird packages (CREATE OR ALTER PACKAGE + PACKAGE BODY).
/// </summary>
public sealed partial class PackageEditorViewModel : ObjectEditorViewModel
{
    private const string StarterHeader = "begin\n    /* Package header declarations */\nend";
    private const string StarterBody = "begin\n    /* Package body implementations */\nend";

    private PackageDefinition? _loaded;

    public PackageEditorViewModel(ActiveConnection connection, string databaseName, string? name)
        : base(connection, databaseName, DatabaseObjectType.Package, name)
    {
    }

    public override bool FillsViewport => true;

    public static IReadOnlyList<SqlSecurityChoice> SqlSecurityChoices => ProcedureEditorViewModel.SqlSecurityChoices;

    [ObservableProperty]
    public partial string NewName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string HeaderSource { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BodySource { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IncludeBody { get; set; } = true;

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SqlSecurity { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double EditorFontSize { get; set; } = 13;

    [ObservableProperty]
    public partial bool SuggestCompletions { get; set; } = true;

    public object? HeaderEditorState { get; set; }

    public object? BodyEditorState { get; set; }

    public event EventHandler<int>? HeaderErrorPositionFound;
    public event EventHandler<int>? BodyErrorPositionFound;
    public event EventHandler<(int Start, int Length)>? HeaderSpanRevealRequested;
    public event EventHandler<(int Start, int Length)>? BodySpanRevealRequested;

    public void RevealHeaderSpan(int start, int length) => HeaderSpanRevealRequested?.Invoke(this, (start, length));
    public void RevealBodySpan(int start, int length) => BodySpanRevealRequested?.Invoke(this, (start, length));

    partial void OnNewNameChanged(string value) => FormChanged();
    partial void OnHeaderSourceChanged(string value) => FormChanged();
    partial void OnBodySourceChanged(string value) => FormChanged();
    partial void OnIncludeBodyChanged(bool value) => FormChanged();
    partial void OnDescriptionChanged(string value) => FormChanged();
    partial void OnSqlSecurityChanged(string value) => FormChanged();

    protected override string NewObjectName => Ddl.StoredName(NewName);

    public override void ApplySettings(AppSettings settings)
    {
        EditorFontSize = settings.EditorFontSize;
        SuggestCompletions = settings.SuggestCompletions;
    }

    protected override async Task LoadAsync(IDatabaseSession session, string name)
    {
        _loaded = await session.DescribePackageAsync(name);
        HeaderSource = _loaded.HeaderSource ?? string.Empty;
        BodySource = _loaded.BodySource ?? string.Empty;
        IncludeBody = !string.IsNullOrWhiteSpace(_loaded.BodySource);
        Description = _loaded.Description ?? string.Empty;
        SqlSecurity = _loaded.SqlSecurity ?? string.Empty;
    }

    protected override void ResetForNew()
    {
        _loaded = null;
        NewName = string.Empty;
        HeaderSource = StarterHeader;
        BodySource = StarterBody;
        IncludeBody = true;
        Description = string.Empty;
        SqlSecurity = string.Empty;
    }

    protected override IReadOnlyList<string> BuildStatements()
    {
        var statements = new List<string>();
        var trimmedHeader = NormalizeBody(HeaderSource);
        var trimmedBody = NormalizeBody(BodySource);

        if (IsNew)
        {
            if (string.IsNullOrWhiteSpace(NewName) || trimmedHeader.Length == 0)
                return statements;

            var name = NewObjectName;
            statements.Add(BuildHeaderStatement("create package", name, trimmedHeader));
            if (IncludeBody && trimmedBody.Length > 0)
                statements.Add(BuildBodyStatement("create package body", name, trimmedBody));
            if (!string.IsNullOrWhiteSpace(Description))
                statements.Add(Ddl.Comment("package", name, Description));
            return statements;
        }

        if (_loaded is null || Name is not { } existing || trimmedHeader.Length == 0)
            return statements;

        var headerChanged = trimmedHeader != NormalizeBody(_loaded.HeaderSource ?? string.Empty);
        var securityChanged = SqlSecurity != (_loaded.SqlSecurity ?? string.Empty);
        if (headerChanged || securityChanged)
            statements.Add(BuildHeaderStatement("create or alter package", existing, trimmedHeader));

        var hadBody = !string.IsNullOrWhiteSpace(_loaded.BodySource);
        var bodyChanged = trimmedBody != NormalizeBody(_loaded.BodySource ?? string.Empty);
        if (!IncludeBody && hadBody)
        {
            statements.Add($"drop package body {Ddl.Quote(existing)}");
        }
        else if (IncludeBody && trimmedBody.Length > 0 && (!hadBody || bodyChanged))
        {
            statements.Add(BuildBodyStatement("create or alter package body", existing, trimmedBody));
        }

        if (Description != (_loaded.Description ?? string.Empty))
            statements.Add(Ddl.Comment("package", existing, Description));

        return statements;
    }

    protected override void OnApplyFailed(CoreException ex, IReadOnlyList<string> statements)
    {
        if (statements.Count == 0)
            return;
        if (SqlScript.ErrorPosition(ex.Message) is not var (line, column))
            return;

        if (statements[0].StartsWith("create", StringComparison.OrdinalIgnoreCase))
        {
            var offset = SqlScript.OffsetOf(HeaderSource, line, column);
            HeaderErrorPositionFound?.Invoke(this, Math.Clamp(offset, 0, HeaderSource.Length));
        }
        else
        {
            var offset = SqlScript.OffsetOf(BodySource, line, column);
            BodyErrorPositionFound?.Invoke(this, Math.Clamp(offset, 0, BodySource.Length));
        }
    }

    private string BuildHeaderStatement(string verb, string name, string header)
    {
        var sb = new StringBuilder();
        sb.Append(verb).Append(' ').Append(Ddl.Quote(name));
        if (!string.IsNullOrEmpty(SqlSecurity))
            sb.AppendLine().Append("sql security ").Append(SqlSecurity.ToLowerInvariant());
        sb.AppendLine().AppendLine("as").Append(header);
        return sb.ToString();
    }

    private static string BuildBodyStatement(string verb, string name, string body)
    {
        var sb = new StringBuilder();
        sb.Append(verb).Append(' ').Append(Ddl.Quote(name)).AppendLine().AppendLine("as").Append(body);
        return sb.ToString();
    }

    private static string NormalizeBody(string text) => text.Replace("\r\n", "\n").Trim();
}

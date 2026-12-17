using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Monitoring;

// One thing the analyzer noticed, with the metadata that shows why.
public sealed record AnalyzerFinding(string Check, DatabaseObjectType Type, string ObjectName, string Evidence)
{
    public string TypeLabel => Type switch
    {
        DatabaseObjectType.Trigger => Strings.Ana_TypeTrigger,
        DatabaseObjectType.Procedure => Strings.Ana_TypeProcedure,
        DatabaseObjectType.Function => Strings.Ana_TypeFunction,
        _ => Strings.Ana_TypeView,
    };
}

// Flags inactive or invalid code, and reports objects with no dependencies or observed executions.
public sealed partial class CodeAnalyzerViewModel : DocumentViewModel, IDatabaseDocument
{
    private const string InactiveSql = """
        select trim(rdb$trigger_name), trim(rdb$relation_name) from rdb$triggers
        where coalesce(rdb$system_flag, 0) = 0 and coalesce(rdb$trigger_inactive, 0) = 1
        order by 1
        """;

    private const string InvalidSql = """
        select 'T', trim(rdb$trigger_name) from rdb$triggers
        where coalesce(rdb$system_flag, 0) = 0 and coalesce(rdb$valid_blr, 1) = 0
        union all
        select 'P', trim(rdb$procedure_name) from rdb$procedures
        where rdb$package_name is null and coalesce(rdb$system_flag, 0) = 0 and coalesce(rdb$valid_blr, 1) = 0
        union all
        select 'F', trim(rdb$function_name) from rdb$functions
        where rdb$package_name is null and coalesce(rdb$system_flag, 0) = 0 and coalesce(rdb$valid_blr, 1) = 0
        order by 1, 2
        """;

    // RDB$DEPENDED_ON_TYPE: 1 view, 5 procedure, 15 function. Packaged routines and legacy UDFs are left out.
    private const string UnreferencedSql = """
        select 'P', trim(trailing from p.rdb$procedure_name) from rdb$procedures p
        where p.rdb$package_name is null and coalesce(p.rdb$system_flag, 0) = 0
          and not exists (select 1 from rdb$dependencies d
                          where d.rdb$depended_on_name = p.rdb$procedure_name and d.rdb$depended_on_type = 5)
        union all
        select 'F', trim(trailing from f.rdb$function_name) from rdb$functions f
        where f.rdb$package_name is null and f.rdb$module_name is null and coalesce(f.rdb$system_flag, 0) = 0
          and not exists (select 1 from rdb$dependencies d
                          where d.rdb$depended_on_name = f.rdb$function_name and d.rdb$depended_on_type = 15)
        union all
        select 'V', trim(r.rdb$relation_name) from rdb$relations r
        where r.rdb$view_source is not null and coalesce(r.rdb$system_flag, 0) = 0
          and not exists (select 1 from rdb$dependencies d
                          where d.rdb$depended_on_name = r.rdb$relation_name and d.rdb$depended_on_type = 1)
        order by 1, 2
        """;

    public CodeAnalyzerViewModel(ActiveConnection connection, string databaseName)
        : base(ContentIdFor(connection), string.Format(CultureInfo.CurrentCulture, Strings.Ana_Tab, databaseName))
    {
        Connection = connection;
    }

    public static string ContentIdFor(ActiveConnection connection) => $"database.codeAnalyzer:{connection.Id}";
    public ActiveConnection Connection { get; }
    public bool HasChanges => false;

    // The shell opens the object's editor.
    public event EventHandler<AnalyzerFinding>? OpenRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial IReadOnlyList<AnalyzerFinding> Findings { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial bool HasLoaded { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenSelectedCommand))]
    public partial AnalyzerFinding? SelectedFinding { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string? Error { get; private set; }

    public bool ShowEmpty => HasLoaded && Findings.Count == 0;

    private bool CanRefresh() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        IsBusy = true;
        Error = null;
        try
        {
            var session = Connection.Session;
            var findings = new List<AnalyzerFinding>();
            foreach (var row in (await session.ExecuteAsync(InactiveSql)).Rows)
                findings.Add(new AnalyzerFinding(Strings.Ana_CheckInactive, DatabaseObjectType.Trigger, (string)row[0]!,
                    row[1] is string table
                        ? string.Format(CultureInfo.CurrentCulture, Strings.Ana_EvidenceInactive, table)
                        : Strings.Ana_EvidenceInactiveDatabase));
            foreach (var row in (await session.ExecuteAsync(InvalidSql)).Rows)
                findings.Add(new AnalyzerFinding(Strings.Ana_CheckInvalid, TypeOf((string)row[0]!), (string)row[1]!, Strings.Ana_EvidenceInvalid));
            foreach (var row in (await session.ExecuteAsync(UnreferencedSql)).Rows)
            {
                var type = TypeOf((string)row[0]!);
                var name = (string)row[1]!;
                if (!Connection.ObservedRoutines.ContainsKey((type, name)))
                    findings.Add(new AnalyzerFinding(Strings.Ana_CheckUnreferenced, type, name, Strings.Ana_EvidenceUnreferenced));
            }

            Findings = findings;
            HasLoaded = true;
            SelectedFinding = null;
        }
        catch (CoreException error)
        {
            Error = error.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static DatabaseObjectType TypeOf(string code) => code switch
    {
        "T" => DatabaseObjectType.Trigger,
        "P" => DatabaseObjectType.Procedure,
        "F" => DatabaseObjectType.Function,
        _ => DatabaseObjectType.View,
    };

    private bool CanOpenSelected() => SelectedFinding is not null;

    [RelayCommand(CanExecute = nameof(CanOpenSelected))]
    private void OpenSelected()
    {
        if (SelectedFinding is { } finding)
            OpenRequested?.Invoke(this, finding);
    }
}

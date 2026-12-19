using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.SqlEditor;

// One tab in the SQL editor's Results / Log strip.
public abstract partial class SqlResultsTabItem : ObservableObject
{
    protected SqlResultsTabItem(string header, string? toolTip)
    {
        Header = header;
        ToolTip = toolTip;
    }

    [ObservableProperty]
    public partial string Header { get; set; }

    public string? ToolTip { get; }

    public abstract bool IsLog { get; }
}

public sealed class ResultOutputTab : SqlResultsTabItem
{
    public ResultOutputTab(ScriptResultTab result)
        : base(result.Header, result.ToolTip)
    {
        Result = result;
        result.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ScriptResultTab.Header))
                Header = result.Header;
            else if (e.PropertyName == nameof(ScriptResultTab.IsPinned))
                OnPropertyChanged(nameof(IsPinned));
        };
    }

    public ScriptResultTab Result { get; }

    public bool IsPinned => Result.IsPinned;

    public override bool IsLog => false;
}

public sealed class LogOutputTab : SqlResultsTabItem
{
    public LogOutputTab()
        : base(Strings.Script_LogTab, null)
    {
    }

    public override bool IsLog => true;

    public void UpdateCounts(int total, int errors)
    {
        if (total == 0)
        {
            Header = Strings.Script_LogTab;
            return;
        }

        Header = errors switch
        {
            0 => string.Format(CultureInfo.CurrentCulture, Strings.Script_LogTabCount, total),
            1 => string.Format(CultureInfo.CurrentCulture, Strings.Script_LogTabCountOneError, total),
            _ => string.Format(CultureInfo.CurrentCulture, Strings.Script_LogTabCountErrors, total, errors),
        };
    }
}

public sealed class StatsOutputTab : SqlResultsTabItem
{
    public StatsOutputTab(QueryExecutionStatsData stats)
        : base(Strings.SqlEditor_StatsTab, null)
    {
        Stats = stats;
    }

    public QueryExecutionStatsData Stats { get; }

    public override bool IsLog => false;
}

public sealed class ProfilerOutputTab : SqlResultsTabItem
{
    public ProfilerOutputTab(ProfilerReportData report)
        : base(Strings.SqlEditor_ProfilerTab, report.Summary)
    {
        Report = report;
    }

    public ProfilerReportData Report { get; }

    public override bool IsLog => false;
}

using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

public sealed partial class ExecutionPlanViewModel(string? error = null) : ObservableObject
{
    private CancellationTokenSource? _loading;

    [ObservableProperty]
    public partial string? Status { get; private set; } = error is null ? Strings.SqlPlan_Loading : null;

    [ObservableProperty]
    public partial string? Error { get; private set; } = error;

    [ObservableProperty]
    public partial string? Summary { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlanText), nameof(HasPlan))]
    public partial bool ShowCompact { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlanText), nameof(HasPlan), nameof(HasBothFormats))]
    private partial ExecutionPlanData? Plan { get; set; }

    public bool HasBothFormats => !string.IsNullOrWhiteSpace(Plan?.Detailed) && !string.IsNullOrWhiteSpace(Plan?.Compact);

    public string? PlanText => ShowCompact && HasBothFormats || string.IsNullOrWhiteSpace(Plan?.Detailed)
        ? Plan?.Compact : Plan.Detailed;

    public bool HasPlan => !string.IsNullOrWhiteSpace(PlanText);

    internal async Task LoadAsync(CheckerConnection checker, string sql)
    {
        using var cancellation = new CancellationTokenSource();
        _loading = cancellation;
        try
        {
            var plan = await checker.GetExecutionPlanAsync(sql, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            Plan = plan;
            Summary = string.IsNullOrWhiteSpace(plan.Detailed) ? null : Summarize(plan.Detailed);
            Status = HasPlan ? null : Strings.SqlPlan_NoPlan;
        }
        catch (CoreException ex) when (!cancellation.IsCancellationRequested)
        {
            Error = ex.Message;
            Status = null;
        }
        catch (Exception ex) when (cancellation.IsCancellationRequested &&
            ex is OperationCanceledException or ObjectDisposedException or CoreException)
        {
        }
        finally
        {
            _loading = null;
        }
    }

    internal void Cancel()
    {
        if (_loading is { IsCancellationRequested: false } cancellation)
        {
            Status = Strings.SqlPlan_Cancelled;
            cancellation.Cancel();
        }
    }

    private static string Summarize(string detailed)
    {
        var tableScans = 0;
        var indexOperations = 0;
        var fullIndexScans = 0;
        foreach (Match match in AccessOperations().Matches(detailed))
        {
            var full = match.Groups["full"].Success;
            if (match.Groups["index"].Success)
            {
                indexOperations++;
                if (full)
                    fullIndexScans++;
            }
            else if (full)
            {
                tableScans++;
            }
        }

        return string.Format(CultureInfo.CurrentCulture, Strings.SqlPlan_Summary, tableScans, indexOperations, fullIndexScans);
    }

    // Only classify access lines with Firebird's Table and Index prefixes. The dialog keeps every line.
    [GeneratedRegex("""^[ \t]*-> (?:(?<index>Index)|Table) "(?:[^"\r\n]|"")*"(?: as "(?:[^"\r\n]|"")*")? (?<full>Full Scan\b)?""",
        RegexOptions.Multiline | RegexOptions.ExplicitCapture)]
    private static partial Regex AccessOperations();
}

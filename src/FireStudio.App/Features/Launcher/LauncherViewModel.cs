using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Connections;
using FireStudio.App.Licensing;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.Launcher;

public enum LauncherActionKind
{
    OpenMainWindow,
    NewConnection,
    OpenLocalFile,
    OpenRecent,
}

public sealed record LauncherResult(LauncherActionKind Kind, RecentConnection? Recent = null);

public sealed record LauncherRecentItem(
    RecentConnection Connection,
    string Name,
    string Location,
    string TimeText,
    bool IsProduction);

public sealed partial class LauncherViewModel : ObservableObject
{
    public const int MaxRecentItems = 8;

    public LauncherViewModel(
        string coreVersion,
        RecentConnections recent,
        SavedConnections saved,
        ILicenseService license,
        TimeProvider clock)
    {
        CoreVersion = coreVersion;

        var productionIds = saved.Items
            .Where(item => item.IsProduction)
            .Select(item => item.Id)
            .ToHashSet();

        var now = clock.GetLocalNow();
        RecentItems = recent.Items
            .Take(MaxRecentItems)
            .Select(item => new LauncherRecentItem(
                item,
                item.Name,
                item.Location,
                FormatLastUsed(item.LastUsed, now),
                item.SavedConnectionId is { } id && productionIds.Contains(id)))
            .ToArray();
        SelectedRecent = RecentItems.FirstOrDefault();

        var status = license.Current;
        var today = DateOnly.FromDateTime(now.DateTime);
        var daysLeft = status.TrialEndsOn is { } ends ? Math.Max(0, ends.DayNumber - today.DayNumber) : 0;
        ShowTrialBadge = status.State != LicenseState.Valid;
        TrialBadgeText = status.State switch
        {
            LicenseState.Trial when daysLeft == 1 => Strings.License_TrialLastDaySummary,
            LicenseState.Trial when daysLeft > 1 => string.Format(Strings.License_TrialSummary, daysLeft),
            LicenseState.Expired => Strings.License_ExpiredSummary,
            LicenseState.Unverified => Strings.License_UnverifiedSummary,
            _ => Strings.License_TrialEndedSummary,
        };
    }

    public string CoreVersion { get; }

    public IReadOnlyList<LauncherRecentItem> RecentItems { get; }

    public bool HasRecent => RecentItems.Count > 0;

    public bool ShowTrialBadge { get; }

    public string TrialBadgeText { get; }

    [ObservableProperty]
    public partial LauncherRecentItem? SelectedRecent { get; set; }

    public event EventHandler<LauncherResult>? Completed;

    public void MoveSelection(int delta)
    {
        if (RecentItems.Count == 0)
            return;

        var index = SelectedRecent is null ? -1 : Array.IndexOf(RecentItems.ToArray(), SelectedRecent);
        var next = index < 0
            ? (delta >= 0 ? 0 : RecentItems.Count - 1)
            : Math.Clamp(index + delta, 0, RecentItems.Count - 1);
        SelectedRecent = RecentItems[next];
    }

    public void ChooseSelected()
    {
        if (SelectedRecent is { } item)
            Completed?.Invoke(this, new LauncherResult(LauncherActionKind.OpenRecent, item.Connection));
    }

    public void ChooseNewConnection() =>
        Completed?.Invoke(this, new LauncherResult(LauncherActionKind.NewConnection));

    public void ChooseOpenFile() =>
        Completed?.Invoke(this, new LauncherResult(LauncherActionKind.OpenLocalFile));

    public void Dismiss() =>
        Completed?.Invoke(this, new LauncherResult(LauncherActionKind.OpenMainWindow));

    private static string FormatLastUsed(DateTimeOffset lastUsed, DateTimeOffset now)
    {
        if (lastUsed == default)
            return string.Empty;

        var elapsed = now - lastUsed;
        if (elapsed.TotalMinutes < 1)
            return Strings.Launcher_JustNow;
        if (elapsed.TotalHours < 1)
            return string.Format(CultureInfo.CurrentCulture, Strings.Launcher_MinutesAgo, (int)elapsed.TotalMinutes);
        if (elapsed.TotalDays < 1)
            return string.Format(CultureInfo.CurrentCulture, Strings.Launcher_HoursAgo, (int)elapsed.TotalHours);
        if (elapsed.TotalDays < 7)
            return string.Format(CultureInfo.CurrentCulture, Strings.Launcher_DaysAgo, (int)elapsed.TotalDays);
        return lastUsed.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
    }
}

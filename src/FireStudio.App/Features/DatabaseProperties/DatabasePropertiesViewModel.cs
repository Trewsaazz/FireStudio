using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.TableData;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.DatabaseProperties;

// One labelled value in the properties document.
public sealed record PropertyRow(string Label, string Value);

// A titled group of rows: General, Storage, State, Transactions.
public sealed record PropertySection(string Title, IReadOnlyList<PropertyRow> Rows);

// A read-only document with what Firebird reports about one open database: engine, on-disk
// structure, character set, size, state and transaction markers. Refresh reads it again.
public sealed partial class DatabasePropertiesViewModel : DocumentViewModel, IDatabaseDocument
{
    public DatabasePropertiesViewModel(ActiveConnection connection, string databaseName)
        : base(ContentIdFor(connection), string.Format(CultureInfo.CurrentCulture, Strings.Properties_Title, databaseName))
    {
        Connection = connection;
        DatabaseName = databaseName;
    }

    public ActiveConnection Connection { get; }

    public string DatabaseName { get; }

    public override DocumentIcon Icon => DocumentIcon.Properties;

    // Nothing here can be changed, so closing never loses work.
    public bool HasChanges => false;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    // The last properties read; kept when a refresh fails, next to the error.
    [ObservableProperty]
    public partial IReadOnlyList<PropertySection> Sections { get; private set; } = [];

    public static string ContentIdFor(ActiveConnection connection) => $"properties:{connection.Id}";

    public async Task LoadAsync()
    {
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var properties = await Connection.Session.GetPropertiesAsync();
            Sections = Describe(properties, IsLocal(Connection), CultureInfo.CurrentCulture);
        }
        catch (CoreException ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanRefresh() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync() => LoadAsync();

    private static bool IsLocal(ActiveConnection connection) => string.IsNullOrEmpty(connection.Session.Settings.Host);

    // The rows shown for a database. Facts the database does not have (Firebird 4+ only ones on a
    // Firebird 3.0 database, an empty description, no secondary files) are left out, not shown empty.
    public static IReadOnlyList<PropertySection> Describe(Bridge.DatabaseProperties p, bool isLocal, CultureInfo culture)
    {
        string Count(long value) => value.ToString("N0", culture);
        string YesNo(bool value) => value ? Strings.Properties_Yes : Strings.Properties_No;

        var general = new List<PropertyRow>
        {
            new(Strings.Properties_Engine, EngineText(p, isLocal, culture)),
            new(Strings.Properties_ServerVersion, p.ServerVersion),
            new(Strings.Properties_Ods, OdsText(p.OdsMajor, p.OdsMinor, culture)),
            new(Strings.Properties_Dialect, p.SqlDialect.ToString(culture)),
            new(Strings.Properties_CharacterSet, p.CharacterSet),
        };
        if (!string.IsNullOrEmpty(p.Owner))
            general.Add(new(Strings.Properties_Owner, p.Owner));
        if (p.Created is { } created)
            general.Add(new(Strings.Properties_Created, created.ToString("g", culture)));
        if (!string.IsNullOrWhiteSpace(p.Description))
            general.Add(new(Strings.Properties_Description, p.Description));
        if (p.SqlSecurityDefiner is { } definer)
            general.Add(new(Strings.Properties_SqlSecurity, definer ? "DEFINER" : "INVOKER"));
        if (!string.IsNullOrEmpty(p.Guid))
            general.Add(new(Strings.Properties_Guid, p.Guid));

        var storage = new List<PropertyRow>
        {
            new(Strings.Properties_File, p.File),
            new(Strings.Properties_Size, string.Format(culture, Strings.Properties_SizeValue,
                ValueFormatter.FormatSize(p.Size, culture), Count(p.Pages))),
            new(Strings.Properties_PageSize, ValueFormatter.FormatSize(p.PageSize, culture)),
            new(Strings.Properties_PageBuffers, string.Format(culture, Strings.Properties_PageBuffersValue,
                Count(p.PageBuffers), ValueFormatter.FormatSize(p.PageBuffers * p.PageSize, culture))),
            new(Strings.Properties_ForcedWrites, YesNo(p.ForcedWrites)),
            new(Strings.Properties_ReserveSpace, YesNo(p.ReserveSpace)),
            new(Strings.Properties_ReadOnly, YesNo(p.ReadOnly)),
        };
        foreach (var file in p.SecondaryFiles)
            storage.Add(new(Strings.Properties_SecondaryFile, string.Format(culture, Strings.Properties_SecondaryFileValue,
                file.Name, Count(file.StartPage))));

        var state = new List<PropertyRow>
        {
            new(Strings.Properties_Shutdown, p.Shutdown switch
            {
                ShutdownMode.Multi => Strings.Properties_ShutdownMulti,
                ShutdownMode.Single => Strings.Properties_ShutdownSingle,
                ShutdownMode.Full => Strings.Properties_ShutdownFull,
                _ => Strings.Properties_ShutdownOnline,
            }),
            new(Strings.Properties_Backup, p.Backup switch
            {
                BackupState.Stalled => Strings.Properties_BackupStalled,
                BackupState.Merge => Strings.Properties_BackupMerge,
                _ => Strings.Properties_BackupNormal,
            }),
        };
        if (p.Replica is { } replica)
            state.Add(new(Strings.Properties_Replica, replica switch
            {
                ReplicaMode.ReadOnly => Strings.Properties_ReplicaReadOnly,
                ReplicaMode.ReadWrite => Strings.Properties_ReplicaReadWrite,
                _ => Strings.Properties_ReplicaNone,
            }));
        state.Add(new(Strings.Properties_Linger, p.Linger == 0
            ? Strings.Properties_Off
            : string.Format(culture, Strings.Properties_Seconds, Count(p.Linger))));

        var transactions = new List<PropertyRow>
        {
            new(Strings.Properties_NextTransaction, Count(p.NextTransaction)),
            new(Strings.Properties_OldestActive, Count(p.OldestActive)),
            new(Strings.Properties_OldestSnapshot, Count(p.OldestSnapshot)),
            new(Strings.Properties_OldestInteresting, Count(p.OldestInteresting)),
            new(Strings.Properties_SweepInterval, p.SweepInterval == 0
                ? Strings.Properties_SweepOff
                : string.Format(culture, Strings.Properties_SweepValue, Count(p.SweepInterval))),
        };

        return
        [
            new(Strings.Properties_General, general),
            new(Strings.Properties_Storage, storage),
            new(Strings.Properties_State, state),
            new(Strings.Properties_Transactions, transactions),
        ];
    }

    // "Firebird 5.0.4, built-in engine"; for a local Firebird 3.0 database, the bundled 3.0 engine.
    private static string EngineText(Bridge.DatabaseProperties p, bool isLocal, CultureInfo culture)
    {
        var format = !isLocal ? Strings.Properties_EngineServer
            : p.OdsMajor < 13 ? Strings.Properties_EngineBundled
            : Strings.Properties_EngineEmbedded;
        return string.Format(culture, format, p.EngineVersion);
    }

    // "13.1 (Firebird 5)": the version that writes this on-disk structure.
    private static string OdsText(int major, int minor, CultureInfo culture)
    {
        var version = (major, minor) switch
        {
            (12, 0) => "3.0",
            (13, 0) => "4.0",
            (13, 1) => "5.0",
            _ => null,
        };
        var ods = string.Create(culture, $"{major}.{minor}");
        return version is null ? ods : string.Format(culture, Strings.Properties_OdsValue, ods, version);
    }
}

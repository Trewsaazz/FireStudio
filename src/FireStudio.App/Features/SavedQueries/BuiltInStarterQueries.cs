namespace FireStudio.App.Features.SavedQueries;

// Read-only Firebird 3.0 & 5.0 compatible DBA diagnostic queries shown behind the dedicated
// Starter Pack filter so they never clutter a user's own saved queries.
public static class BuiltInStarterQueries
{
    private static readonly DateTimeOffset BaselineTimestamp = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static IReadOnlyList<SavedQueryEntry> All { get; } =
    [
        Entry(
            "transaction-horizon",
            "00000000-0000-0000-0000-000000000101",
            "Transaction horizon & gap",
            "Shows OIT, OAT, OST, Next transaction and the active transaction gap.",
            ["transactions", "diagnostics", "sweep"],
            """
            select
                d.mon$oldest_transaction as oit,
                d.mon$oldest_active as oat,
                d.mon$oldest_snapshot as ost,
                d.mon$next_transaction as next_tx,
                (d.mon$oldest_active - d.mon$oldest_transaction) as oit_gap,
                (d.mon$next_transaction - d.mon$oldest_active) as active_gap
            from mon$database d
            """),
        Entry(
            "active-attachments",
            "00000000-0000-0000-0000-000000000102",
            "Active attachments & clients",
            "Lists connected database attachments with user, remote address and client process.",
            ["attachments", "monitoring"],
            """
            select
                a.mon$attachment_id as attachment_id,
                a.mon$user as user_name,
                a.mon$role as role_name,
                a.mon$remote_address as remote_address,
                a.mon$remote_process as remote_process,
                a.mon$state as state,
                a.mon$timestamp as connected_at
            from mon$attachments a
            order by a.mon$attachment_id
            """),
        Entry(
            "running-statements",
            "00000000-0000-0000-0000-000000000103",
            "Currently running statements",
            "Lists active SQL statements from other attachments excluding this connection.",
            ["statements", "monitoring", "performance"],
            """
            select
                s.mon$statement_id as statement_id,
                s.mon$attachment_id as attachment_id,
                a.mon$user as user_name,
                s.mon$transaction_id as transaction_id,
                s.mon$state as state,
                s.mon$timestamp as started_at,
                s.mon$sql_text as sql_text
            from mon$statements s
            join mon$attachments a on a.mon$attachment_id = s.mon$attachment_id
            where s.mon$attachment_id <> current_connection
              and s.mon$state <> 0
            order by s.mon$timestamp
            """),
        Entry(
            "database-summary",
            "00000000-0000-0000-0000-000000000104",
            "Database page & configuration summary",
            "Reports page size, allocated pages, SQL dialect, sweep interval and forced writes.",
            ["database", "storage", "configuration"],
            """
            select
                d.mon$database_name as database_name,
                d.mon$page_size as page_size,
                d.mon$pages as allocated_pages,
                d.mon$page_buffers as page_buffers,
                d.mon$sql_dialect as sql_dialect,
                d.mon$sweep_interval as sweep_interval,
                d.mon$forced_writes as forced_writes,
                d.mon$read_only as read_only_flag
            from mon$database d
            """),
        Entry(
            "index-selectivity",
            "00000000-0000-0000-0000-000000000105",
            "Index selectivity & inactive indexes",
            "Lists user indexes, their columns, active state and stored selectivity.",
            ["indexes", "performance"],
            """
            select
                trim(i.rdb$relation_name) as table_name,
                trim(i.rdb$index_name) as index_name,
                i.rdb$unique_flag as is_unique,
                i.rdb$index_inactive as is_inactive,
                i.rdb$statistics as selectivity,
                list(trim(s.rdb$field_name), ', ') as columns
            from rdb$indices i
            left join rdb$index_segments s on s.rdb$index_name = i.rdb$index_name
            where coalesce(i.rdb$system_flag, 0) = 0
            group by 1, 2, 3, 4, 5
            order by 1, 2
            """),
        Entry(
            "user-generators",
            "00000000-0000-0000-0000-000000000106",
            "User generators / sequences",
            "Lists user-defined generators (sequences) with their increment and initial value.",
            ["generators", "schema"],
            """
            select
                trim(g.rdb$generator_name) as generator_name,
                g.rdb$initial_value as initial_value,
                g.rdb$generator_increment as increment_by
            from rdb$generators g
            where coalesce(g.rdb$system_flag, 0) = 0
            order by 1
            """),
        Entry(
            "user-triggers",
            "00000000-0000-0000-0000-000000000107",
            "User triggers & active state",
            "Lists user triggers, target table/event, sequence and whether each trigger is inactive.",
            ["triggers", "schema"],
            """
            select
                trim(t.rdb$trigger_name) as trigger_name,
                trim(t.rdb$relation_name) as table_name,
                t.rdb$trigger_type as trigger_type,
                t.rdb$trigger_sequence as sequence_no,
                coalesce(t.rdb$trigger_inactive, 0) as is_inactive
            from rdb$triggers t
            where coalesce(t.rdb$system_flag, 0) = 0
            order by 2, 4, 1
            """),
        Entry(
            "user-relations",
            "00000000-0000-0000-0000-000000000108",
            "User tables & views inventory",
            "Lists user tables and views with relation type and external/temporary metadata.",
            ["tables", "views", "schema"],
            """
            select
                trim(r.rdb$relation_name) as object_name,
                case
                    when r.rdb$view_blr is not null then 'VIEW'
                    else 'TABLE'
                end as object_kind,
                r.rdb$relation_type as relation_type,
                trim(r.rdb$owner_name) as owner_name
            from rdb$relations r
            where coalesce(r.rdb$system_flag, 0) = 0
            order by 2, 1
            """),
    ];

    private static SavedQueryEntry Entry(
        string slug,
        string id,
        string title,
        string description,
        IReadOnlyList<string> tags,
        string sql)
    {
        var query = new SavedQuery
        {
            Id = Guid.Parse(id),
            Title = title,
            Description = description,
            Sql = sql.Trim(),
            Folder = string.Empty,
            Tags = tags,
            Parameters = [],
            ConnectionId = null,
            IsPinned = false,
            CreatedUtc = BaselineTimestamp,
            UpdatedUtc = BaselineTimestamp,
        };
        return new SavedQueryEntry(
            QueryKey: $"builtin:{slug}",
            Query: query,
            Source: SavedQuerySourceKind.BuiltIn,
            IsReadOnly: true,
            Safety: SavedQuerySafetyKind.ReadOnly);
    }
}

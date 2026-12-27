using System.Globalization;
using System.Net;
using System.Text;
using FireStudio.App.Connections;
using FireStudio.App.Features.SchemaCompare;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.DatabaseDocumentation;

internal static class DatabaseDocumentationReport
{
    // The exported document has its own print palette and copies cleanly between machines.
    private const string Styles = """
        :root { color-scheme: light; color: #242025; background: #f7f5f4; font: 16px/1.5 'Segoe UI', sans-serif; }
        body { margin: 0; }
        main { box-sizing: border-box; max-width: 76rem; margin: auto; padding: 2rem clamp(1rem, 5vw, 4rem); background: white; }
        header { padding-bottom: 1.25rem; border-bottom: 2px solid #78374e; }
        h1, h2, h3 { line-height: 1.25; overflow-wrap: anywhere; }
        h1 { margin: .25rem 0 1rem; font-size: 2.15rem; }
        h2 { margin: 2rem 0 .8rem; color: #672a40; }
        h3 { margin: 1.3rem 0 .45rem; }
        .report-label { margin: 0; font-weight: 600; }
        .details { display: flex; flex-wrap: wrap; gap: .75rem 2rem; margin: 0; }
        .details dt { font-weight: 600; }
        .details dd { margin: 0; overflow-wrap: anywhere; }
        nav ul { display: flex; flex-wrap: wrap; gap: .25rem 1.6rem; padding-left: 1.2rem; }
        a { color: #732f48; text-underline-offset: .15em; }
        article { border-top: 1px solid #dcd5d8; }
        .description, .column-note { white-space: pre-wrap; overflow-wrap: anywhere; }
        table { width: 100%; margin: .65rem 0; table-layout: fixed; border-collapse: collapse; }
        th, td { padding: .36rem .45rem; border-bottom: 1px solid #e6e1e3; vertical-align: top; text-align: left; overflow-wrap: anywhere; }
        thead { background: #f4eff1; }
        thead th:nth-child(3) { width: 11%; }
        thead th:last-child { width: 28%; }
        code { font-family: Consolas, 'Courier New', monospace; overflow-wrap: anywhere; }
        pre { margin: .5rem 0 1.15rem; padding: .65rem; background: #f7f5f6; border-left: 2px solid #ae8192; white-space: pre-wrap; overflow-wrap: anywhere; }
        .constraints { padding-left: 1.2rem; }
        @page { margin: 15mm; }
        @media print {
          :root { font-size: 10pt; background: white; }
          main { max-width: none; padding: 0; }
          h1 { font-size: 21pt; }
          h1, h2, h3, .constraints-label { break-after: avoid; }
          thead { display: table-header-group; }
          tr, li { break-inside: avoid; }
        }
        """;

    public static Task<string> LoadAsync(IDatabaseSession session, string displayName, IProgress<string>? progress, CancellationToken token) =>
        Task.Run(async () =>
        {
            using var attachment = await session.OpenAnotherAsync(token).ConfigureAwait(false);
            var schema = await DatabaseSchemaLoader.LoadAsync(attachment, displayName, progress, token).ConfigureAwait(false);
            return Render(schema, attachment.Details, token);
        }, token);

    internal static string Render(DatabaseSchemaSnapshot schema, DatabaseDetails details, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var sections = new List<Section>();
        if (schema.Tables.Count > 0)
            sections.Add(new("tables", Strings.Explorer_Tables, output => AppendTables(output, schema, token)));

        Add("views", Strings.Explorer_Views, schema.Views, item => item.Description, item => SchemaObjectDdl.View(item, includeComment: false));
        Add("procedures", Strings.Explorer_Procedures, schema.Procedures, item => item.Description, item => SchemaObjectDdl.Procedure(item, schema.OdsMajor, false));
        Add("functions", Strings.Explorer_Functions, schema.Functions, item => item.Description, item => item.Legacy
            ? string.Format(CultureInfo.CurrentCulture, Strings.DatabaseDocs_LegacyFunction, item.Entrypoint, item.ModuleName)
            : SchemaObjectDdl.Function(item, schema.OdsMajor, false));
        Add("packages", Strings.Explorer_Packages, schema.Packages, item => item.Description, item => SchemaObjectDdl.Package(item, schema.OdsMajor, false));
        Add("triggers", Strings.Explorer_Triggers, schema.Triggers, item => item.Description, item => SchemaObjectDdl.Trigger(item, schema.OdsMajor, false));
        Add("domains", Strings.Explorer_Domains, schema.Domains, item => item.Description, SchemaObjectDdl.DomainCreate);
        Add("sequences", Strings.Explorer_Generators, schema.Generators, item => item.Description, SchemaObjectDdl.GeneratorCreate);
        Add("exceptions", Strings.Explorer_Exceptions, schema.Exceptions, item => item.Description, SchemaObjectDdl.ExceptionCreate);
        Add("roles", Strings.Explorer_Roles, schema.Roles, item => item.Description, SchemaObjectDdl.RoleCreate);
        Add("indexes", Strings.Explorer_Indices, schema.Indices, item => item.Description, item => SchemaObjectDdl.Index(item, includeComment: false));

        var title = string.Format(CultureInfo.CurrentCulture, Strings.DatabaseDocs_TabTitle, schema.Name);
        var output = new StringBuilder();
        output.AppendLine("<!doctype html>").AppendLine($"<html lang=\"{Encode(CultureInfo.CurrentUICulture.IetfLanguageTag)}\">");
        output.AppendLine("<head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        output.AppendLine("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'\">");
        output.AppendLine($"<title>{Encode(title)}</title><style>").AppendLine(Styles).AppendLine("</style></head>");
        output.AppendLine("<body><main><header>");
        output.AppendLine($"<p class=\"report-label\">{Encode(Strings.DatabaseDocs_ReportTitle)}</p><h1>{Encode(schema.Name)}</h1>");
        output.AppendLine("<dl class=\"details\">");
        Detail(Strings.Properties_ServerVersion, details.ServerVersion);
        Detail(Strings.Properties_Ods, FormattableString.Invariant($"{details.OdsMajor}.{details.OdsMinor}"));
        Detail(Strings.Properties_Dialect, details.SqlDialect.ToString(CultureInfo.InvariantCulture));
        output.AppendLine("</dl></header>");

        if (sections.Count == 0)
            output.AppendLine($"<p>{Encode(Strings.DatabaseDocs_Empty)}</p>");
        else
        {
            output.AppendLine($"<nav aria-labelledby=\"contents\"><h2 id=\"contents\">{Encode(Strings.DatabaseDocs_Contents)}</h2><ul>");
            foreach (var section in sections)
                output.AppendLine($"<li><a href=\"#{section.Id}\">{Encode(section.Label)}</a></li>");
            output.AppendLine("</ul></nav>");
            foreach (var section in sections)
            {
                token.ThrowIfCancellationRequested();
                output.AppendLine($"<section aria-labelledby=\"{section.Id}\"><h2 id=\"{section.Id}\">{Encode(section.Label)}</h2>");
                section.Append(output);
                output.AppendLine("</section>");
            }
        }
        return output.AppendLine("</main></body></html>").ToString();

        void Detail(string label, string? value) => output.AppendLine($"<div><dt>{Encode(label)}</dt><dd>{Encode(value)}</dd></div>");

        void Add<T>(string id, string label, IReadOnlyDictionary<string, T> definitions, Func<T, string?> description, Func<T, string> sql)
        {
            if (definitions.Count == 0)
                return;
            sections.Add(new(id, label, builder =>
            {
                foreach (var (name, value) in definitions.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    token.ThrowIfCancellationRequested();
                    builder.AppendLine($"<article><h3 id=\"{ObjectId(id, name)}\">{Encode(name)}</h3>");
                    AppendDescription(builder, description(value));
                    builder.AppendLine($"<pre><code>{Encode(sql(value))}</code></pre></article>");
                }
            }));
        }
    }

    private static void AppendTables(StringBuilder output, DatabaseSchemaSnapshot schema, CancellationToken token)
    {
        foreach (var (name, entry) in schema.Tables.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var table = entry.Definition;
            var heading = ObjectId("tables", name);
            output.AppendLine($"<article><h3 id=\"{heading}\">{Encode(name)}</h3>");
            AppendDescription(output, table.Description);
            output.AppendLine($"<table aria-labelledby=\"{heading}\"><thead><tr>");
            foreach (var label in new[] { Strings.DatabaseDocs_Column, Strings.DatabaseDocs_Type, Strings.DatabaseDocs_Nullable,
                         Strings.DatabaseDocs_Default, Strings.DatabaseDocs_Description })
                output.AppendLine($"<th scope=\"col\">{Encode(label)}</th>");
            output.AppendLine("</tr></thead><tbody>");

            foreach (var column in table.Columns)
            {
                token.ThrowIfCancellationRequested();
                DomainDefinition? domain = null;
                if (!string.IsNullOrEmpty(column.Domain))
                    schema.Domains.TryGetValue(column.Domain, out domain);
                var required = column.NotNull || domain?.NotNull == true;
                var defaultValue = string.IsNullOrEmpty(column.DefaultValue) ? domain?.DefaultValue : column.DefaultValue;
                var expression = column switch
                {
                    { ComputedBy.Length: > 0 } => SchemaObjectDdl.ComputedClause(column),
                    { Identity: true } => SchemaObjectDdl.IdentityClause(column, schema.OdsMajor),
                    _ => defaultValue,
                };
                output.Append($"<tr><th scope=\"row\"><code>{Encode(column.Name)}</code></th><td><code>{Encode(column.DataType)}</code>");
                if (domain is not null)
                    output.Append($"<br><a href=\"#{ObjectId("domains", column.Domain)}\">{Encode(column.Domain)}</a>");
                output.Append($"</td><td>{Encode(required ? Strings.Properties_No : Strings.Properties_Yes)}</td><td><code>{Encode(expression)}</code></td>");
                output.AppendLine($"<td class=\"column-note\">{Encode(column.Description)}</td></tr>");
            }
            output.AppendLine("</tbody></table>");
            AppendConstraints(output, schema.Tables, table);
            output.AppendLine("</article>");
        }
    }

    private static void AppendConstraints(StringBuilder output, IReadOnlyDictionary<string, TableSchemaEntry> tables, TableDefinition table)
    {
        if (table.PrimaryKey.Count + table.UniqueKeys.Count + table.Checks.Count + table.ForeignKeys.Count == 0)
            return;
        output.AppendLine($"<p class=\"constraints-label\"><strong>{Encode(Strings.DatabaseDocs_Constraints)}</strong></p><ul class=\"constraints\">");
        if (table.PrimaryKey.Count != 0)
            Constraint(SchemaObjectDdl.PrimaryKeyClause(table.PrimaryKeyName, table.PrimaryKey));
        foreach (var unique in table.UniqueKeys)
            Constraint(SchemaObjectDdl.UniqueClause(unique));
        foreach (var check in table.Checks)
            Constraint(SchemaObjectDdl.CheckClause(check));
        foreach (var foreign in table.ForeignKeys)
            Constraint(SchemaObjectDdl.ForeignKeyClause(foreign), tables.ContainsKey(foreign.ReferencedTable) ? ObjectId("tables", foreign.ReferencedTable) : null);
        output.AppendLine("</ul>");

        void Constraint(string sql, string? target = null)
        {
            var code = $"<code>{Encode(sql)}</code>";
            output.AppendLine(target is null ? $"<li>{code}</li>" : $"<li><a href=\"#{target}\">{code}</a></li>");
        }
    }

    private static void AppendDescription(StringBuilder output, string? description)
    {
        if (!string.IsNullOrWhiteSpace(description))
            output.AppendLine($"<p class=\"description\">{Encode(description)}</p>");
    }

    private static string Encode(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    private static string ObjectId(string section, string name) => $"{section}-{Convert.ToHexString(Encoding.UTF8.GetBytes(name))}";

    private sealed record Section(string Id, string Label, Action<StringBuilder> Append);
}

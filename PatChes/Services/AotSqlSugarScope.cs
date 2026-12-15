using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using PatChes.Services.Interface;
using System.Linq;
using System.Threading.Tasks;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using SqlSugar;

namespace PatChes.Services;

/// <summary>
/// A NativeAOT-safe <see cref="SqlSugarScope"/> subclass.
/// SqlSugar's default <see cref="SqlSugarScope.GetContext"/> inspects <see cref="System.Diagnostics.StackTrace"/>
/// to detect <c>IAsyncStateMachine</c> frames and falls back to <c>ThreadLocal</c> when none are found.
/// Under NativeAOT, <c>StackFrame.GetMethod()</c> returns <c>null</c> for compiled async state machines,
/// causing <see cref="SqlSugarScope"/> to silently fall back to <c>ThreadLocal</c> and split open SQLite
/// transactions across thread-pool threads (self-deadlocking with SQLITE_BUSY for <c>CommandTimeOut = 300s</c>).
/// Always storing the scoped client in <see cref="CallContextAsync{T}"/> (<c>AsyncLocal</c>) works
/// identically for both synchronous and asynchronous execution without stack walking.
/// </summary>
public sealed class AotSqlSugarScope : SqlSugarScope
{
    private readonly List<ConnectionConfig> _configs;
    private readonly Action<SqlSugarClient>? _configAction;
    private readonly string _scopeKey;

    public AotSqlSugarScope(List<ConnectionConfig> configs, Action<SqlSugarClient>? configAction = null)
        : base(configs, configAction)
    {
        _configs = configs;
        _configAction = configAction;
        _scopeKey = $"AotSqlSugarScope_{Guid.NewGuid():N}";
    }

    protected override SqlSugarClient GetContext()
    {
        var data = CallContextAsync<SqlSugarClient>.GetData(_scopeKey);
        if (data == null)
        {
            var copyConfigs = _configs.Select(UtilMethods.CopyConfig).ToList();
            data = new SqlSugarClient(copyConfigs);
            _configAction?.Invoke(data);
            CallContextAsync<SqlSugarClient>.SetData(_scopeKey, data);
        }

        return data;
    }

    public SqlSugarClient CreateIsolatedClient()
    {
        var copyConfigs = _configs.Select(UtilMethods.CopyConfig).ToList();
        var client = new SqlSugarClient(copyConfigs);
        _configAction?.Invoke(client);
        return client;
    }
}

internal static class SqliteMetadataBatchSave
{
    private const int PageSize = 500;

    public static async Task<int> SaveAsync<TDto>(
        ISqlSugarClient sqlSugar, ICurrentProjectService currentProjectService, string table,
        IReadOnlyList<TDto> dtos, string[] columns, Func<TDto, object?[]> values,
        IIssueService? issueService = null, bool updateOnly = false, bool saveClauses = false)
        where TDto : BaseDto
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;
        if (projectId <= 0 || dtos.Count == 0)
            return 0;

        var updates = new Dictionary<int, TDto>();
        var inserts = new List<TDto>();
        var seen = new HashSet<TDto>(ReferenceEqualityComparer.Instance);
        foreach (var dto in dtos)
        {
            if (dto.CdiscDataType != dataType || (dto.ProjectId != 0 && dto.ProjectId != projectId))
                continue;
            if (dto.Id > 0)
                updates[dto.Id] = dto;
            else if (dto.Id == 0 && !updateOnly && seen.Add(dto))
                inserts.Add(dto);
        }
        if (inserts.Count + updates.Count == 0)
            return 0;

        var db = sqlSugar.AsTenant().GetConnection("project");
        if (db.Ado.Transaction != null)
            throw new InvalidOperationException("Metadata batch saves must own their project transaction.");
        var saved = new List<(BaseDto Dto, int Id)>();
        var clauses = new List<(WhereClauseDto Dto, int Id, int Parent)>();
        await db.Ado.BeginTranAsync();
        try
        {
            // Match updates before allocating IDs: a stale ID must never target a new row in this batch.
            foreach (var page in updates.Chunk(PageSize))
            {
                var rows = page.Select(pair => new MetadataSqlRow(pair.Key, values(pair.Value)));
                var sql = UpdateSql(table, columns, "t.ProjectId = @project AND t.CdiscDataType = @type");
                using var reader = await db.Ado.GetDataReaderAsync(sql + " RETURNING [Id]",
                    Batch(rows, columns.Length), new SugarParameter("@project", projectId), new SugarParameter("@type", (int)dataType));
                while (reader.Read())
                {
                    var id = reader.GetInt32(0);
                    saved.Add((updates[id], id));
                }
            }
            if (inserts.Count != 0)
            {
                // Under the SQLite write transaction, reserve explicit IDs. RETURNING has no ordering guarantee.
                var first = await GetNextIdentityAsync(db, table);
                var rows = inserts.Select((dto, i) =>
                {
                    var id = checked(first + i);
                    saved.Add((dto, id));
                    return new MetadataSqlRow(id, [.. values(dto), projectId, (int)dataType]);
                });
                await InsertRowsAsync(db, table, [.. columns, "ProjectId", "CdiscDataType"], rows);
            }
            if (saveClauses)
                await SaveClausesAsync(db, saved, clauses);
            if (issueService != null && saved.Count != 0)
            {
                var items = saved.Select(row => (row.Dto.ProjectId == projectId ? row.Dto :
                    new BaseDto { ProjectId = projectId, CdiscDataType = dataType, Errors = row.Dto.Errors }, row.Id)).ToArray();
                if (issueService is IssueService)
                    await IssueService.SyncErrorDictionariesAsync(db, items, typeof(TDto).Name);
                else
                    await issueService.SyncErrorDictionariesAsync(items, typeof(TDto).Name);
            }
            await db.Ado.CommitTranAsync();
        }
        catch
        {
            await db.Ado.RollbackTranAsync();
            throw;
        }

        foreach (var (dto, id) in saved)
        {
            dto.ProjectId = projectId;
            dto.Id = id;
        }
        foreach (var (dto, id, parent) in clauses)
        {
            dto.ValueLevelId = parent;
            dto.Id = id;
        }
        return saved.Count;
    }

    private static async Task SaveClausesAsync(ISqlSugarClient db, List<(BaseDto Dto, int Id)> saved,
        List<(WhereClauseDto Dto, int Id, int Parent)> persisted)
    {
        // WhereClause has no project columns. Only use parents matched by the scoped update above.
        var parents = saved.Select(x => (Level: (ValueLevelDto)x.Dto, x.Id))
            .Where(x => x.Level.WhereClauses != null || x.Level.WhereClause == string.Empty).ToList();
        var existing = new Dictionary<int, int>();
        foreach (var page in parents.Where(x => x.Level.Id > 0).Select(x => x.Id).Chunk(PageSize))
        {
            using var reader = await db.Ado.GetDataReaderAsync("""
                SELECT Id, ValueLevelId FROM [WhereClause]
                WHERE ValueLevelId IN (SELECT value FROM json_each(@ids))
                """, Ids(page));
            while (reader.Read())
                existing.Add(reader.GetInt32(0), reader.GetInt32(1));
        }

        string[] columns = ["ValueLevelId", "Variable", "VariableId", "Comparator", "Values"];
        var edits = new Dictionary<int, (WhereClauseDto Dto, int Parent)>();
        var newRows = new List<(WhereClauseDto Dto, int Parent)>();
        var seen = new Dictionary<WhereClauseDto, int>(ReferenceEqualityComparer.Instance);
        foreach (var (level, parent) in parents)
        foreach (var clause in level.WhereClauses ?? [])
        {
            if (!seen.TryAdd(clause, parent))
            {
                if (seen[clause] != parent)
                    throw new InvalidOperationException("A condition cannot be shared by multiple rows.");
                if (clause.Id == 0)
                    continue;
            }
            if (clause.Id == 0)
            {
                newRows.Add((clause, parent));
                continue;
            }
            if (!existing.TryGetValue(clause.Id, out var owner) || owner != parent)
                throw new InvalidOperationException("The condition no longer belongs to this value level.");
            // As for roots, the last edit wins, but every occurrence must belong to this parent.
            edits[clause.Id] = (clause, parent);
        }
        foreach (var (id, edit) in edits)
        {
            existing.Remove(id);
            persisted.Add((edit.Dto, id, edit.Parent));
        }
        foreach (var page in existing.Keys.Chunk(PageSize))
            await db.Ado.ExecuteCommandAsync("DELETE FROM [WhereClause] WHERE Id IN (SELECT value FROM json_each(@ids))", Ids(page));
        foreach (var page in edits.Select(pair => ClauseRow(pair.Value.Dto, pair.Key, pair.Value.Parent)).Chunk(PageSize))
        {
            var sql = UpdateSql("WhereClause", columns, "t.ValueLevelId = json_extract(b.value, '$[1]')");
            if (await db.Ado.ExecuteCommandAsync(sql, Batch(page, columns.Length)) != page.Length)
                throw new InvalidOperationException("Some conditions could not be updated.");
        }
        if (newRows.Count == 0)
            return;
        var first = await GetNextIdentityAsync(db, "WhereClause");
        var rows = newRows.Select((x, i) =>
        {
            var id = checked(first + i);
            persisted.Add((x.Dto, id, x.Parent));
            return ClauseRow(x.Dto, id, x.Parent);
        });
        await InsertRowsAsync(db, "WhereClause", columns, rows);

        static MetadataSqlRow ClauseRow(WhereClauseDto dto, int id, int parent) =>
            new(id, [parent, dto.Variable, dto.VariableId, dto.Comparator, dto.Values]);
        static SugarParameter Ids(int[] ids) => new("@ids", $"[{string.Join(',', ids)}]");
    }

    private static async Task<int> GetNextIdentityAsync(ISqlSugarClient projectDb, string table)
    {
        using var reader = await projectDb.Ado.GetDataReaderAsync($"""
            SELECT COALESCE(MAX([Id]), 0),
                   COALESCE((SELECT [seq] FROM [sqlite_sequence] WHERE [name] = @table), 0)
            FROM {Quote(table)}
            """, new SugarParameter("@table", table));
        if (!reader.Read())
            throw new InvalidOperationException($"Could not read the identity sequence for {table}.");
        return checked((int)(Math.Max(reader.GetInt64(0), reader.GetInt64(1)) + 1));
    }

    private static async Task InsertRowsAsync(ISqlSugarClient db, string table, string[] columns,
        IEnumerable<MetadataSqlRow> rows)
    {
        var fields = Enumerable.Range(0, columns.Length + 1).Select(i => $"json_extract(b.value, '$[{i}]')");
        var sql = $"""
            INSERT INTO {Quote(table)} ([Id], {string.Join(", ", columns.Select(Quote))})
            SELECT {string.Join(", ", fields)} FROM json_each(@batch) AS b
            """;
        foreach (var page in rows.Chunk(PageSize))
            if (await db.Ado.ExecuteCommandAsync(sql, Batch(page, columns.Length)) != page.Length)
                throw new InvalidOperationException($"Not all {table} rows were inserted.");
    }

    private static string UpdateSql(string table, string[] columns, string scope)
    {
        var assignments = columns.Select((column, i) => $"{Quote(column)} = json_extract(b.value, '$[{i + 1}]')");
        // NOT INDEXED still permits INTEGER PRIMARY KEY lookups. Otherwise SQLite can
        // walk the project index first and rescan json_each for every row in the project.
        return $"""
            UPDATE {Quote(table)} AS t NOT INDEXED SET {string.Join(", ", assignments)}
            FROM json_each(@batch) AS b
            WHERE t.Id = json_extract(b.value, '$[0]') AND {scope}
            """;
    }

    // Bind one bounded page, not a parameter per cell. Write only persisted scalar fields;
    // no reflection over DTOs, navigation properties, or UI state under NativeAOT.
    private static SugarParameter Batch(IEnumerable<MetadataSqlRow> rows, int width)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartArray();
        foreach (var row in rows)
        {
            if (row.Values.Length != width)
                throw new InvalidOperationException("Metadata columns and values do not match.");
            writer.WriteStartArray();
            writer.WriteNumberValue(row.Id);
            foreach (var value in row.Values)
                switch (value)
                {
                    case null: writer.WriteNullValue(); break;
                    case string text: writer.WriteStringValue(text); break;
                    case int number: writer.WriteNumberValue(number); break;
                    case float order: writer.WriteNumberValue((double)order); break;
                    case bool flag: writer.WriteBooleanValue(flag); break;
                    default: throw new InvalidOperationException($"Unsupported metadata type: {value.GetType()}.");
                }
            writer.WriteEndArray();
        }
        writer.WriteEndArray();
        writer.Flush();
        return new SugarParameter("@batch", Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    private static string Quote(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(character => !char.IsLetterOrDigit(character) && character != '_'))
            throw new ArgumentException("Invalid SQLite identifier.", nameof(name));
        return $"[{name}]";
    }
}

internal sealed record MetadataSqlRow(int Id, object?[] Values);

public static class SqlSugarClientExtensions
{
    public static SqlSugarClient CreateIsolatedClient(this ISqlSugarClient sqlSugar)
    {
        if (sqlSugar is AotSqlSugarScope aotScope)
            return aotScope.CreateIsolatedClient();

        sqlSugar.AsTenant().IsAnyConnection("setting");
        return sqlSugar.CopyNew();
    }
}

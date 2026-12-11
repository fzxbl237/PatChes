using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LiteDB;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services.Interface;

namespace PatChes.Services;

internal sealed record TrialDesignDraft(IReadOnlyList<IReadOnlyDictionary<string, string>> Rows, IReadOnlySet<int> OptionalPresetIndices);

public sealed class TrialDesignStore(ILiteDatabase files, ISdtmXptImportService reader)
{
    internal const string CollectionName = "trial_design_drafts";

    // A missing draft and an intentionally saved empty draft are different.
    public IReadOnlyList<IReadOnlyDictionary<string, string>>? ReadDraft(int projectId) => ReadDraftRecords(projectId)?.Rows;

    internal TrialDesignDraft? ReadDraftRecords(int projectId)
    {
        var document = files.GetCollection(CollectionName).FindById(projectId);
        if (document is null) return null;
        var rows = document["rows"].AsArray.Select(row => (IReadOnlyDictionary<string, string>)
            row.AsDocument.ToDictionary(cell => cell.Key, cell => cell.Value.AsString, StringComparer.OrdinalIgnoreCase)).ToArray();
        var placeholders = document["optionalPresets"];
        return new TrialDesignDraft(rows, placeholders.IsArray ? placeholders.AsArray.Select(value => value.AsInt32).ToHashSet() : []);
    }

    public void SaveDraft(int projectId, IReadOnlyList<IReadOnlyDictionary<string, string>> rows) =>
        SaveDraft(projectId, new TrialDesignDraft(rows, new HashSet<int>()));

    internal void SaveDraft(int projectId, TrialDesignDraft draft)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(projectId);
        var records = new BsonArray();
        foreach (var row in draft.Rows)
        {
            var record = new BsonDocument();
            foreach (var (name, value) in row)
                record[name] = value;
            records.Add(record);
        }
        var placeholders = new BsonArray();
        foreach (var index in draft.OptionalPresetIndices) placeholders.Add(index);
        files.GetCollection(CollectionName).Upsert(new BsonDocument
        {
            ["_id"] = projectId, ["rows"] = records, ["optionalPresets"] = placeholders
        });
    }

    public async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>?> ReadSourceAsync(int projectId, CancellationToken token)
    {
        var file = files.GetCollection<ProjectFile>("project_files").Query()
            .Where(f => f.ProjectId == projectId && f.FileType == ProjectFileType.Sdtm)
            .OrderByDescending(f => f.UploadedAt).ToList()
            .FirstOrDefault(f => string.Equals(f.FileName, "ts.xpt", StringComparison.OrdinalIgnoreCase));
        if (file is null)
            return null;

        var data = await reader.ReadDataAsync(file, token) ?? throw new InvalidDataException("Cannot read project ts.xpt.");
        if (!new[] { "STUDYID", "DOMAIN", "TSSEQ", "TSPARMCD", "TSPARM", "TSVAL" }
            .All(name => data.Columns.Contains(name, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidDataException("Missing required Trial Summary columns in ts.xpt.");
        return data.Rows.Select(row => (IReadOnlyDictionary<string, string>)data.Columns
            .Select((name, i) => KeyValuePair.Create(name.ToUpperInvariant(), row[i] ?? string.Empty))
            .ToDictionary(StringComparer.OrdinalIgnoreCase)).ToArray();
    }
}

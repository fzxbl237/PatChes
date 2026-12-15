using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LiteDB;
using PatChes.Models;
using PatChes.Models.Settings;
using PatChes.Services.Interface;
using Pinnacle21.Validator.Api.Model;
using Pinnacle21.Validator.Data;
using Pinnacle21.Validator.Temporal;
using SqlSugar;

namespace PatChes.Services;

internal interface IXptPreviewReader
{
    Task<XptPreview?> OpenPreviewAsync(ProjectFile file, CancellationToken cancellationToken);
}

// Only metadata survives between requests. Each worker owns its cursor, including on cancellation.
internal sealed class XptPreview(
    IReadOnlyList<string> columns, int count, Func<CancellationToken, SasTransportDataSource> open)
{
    public IReadOnlyList<string> Columns => columns;
    public int Count => count;

    public Task<string?[][]> ReadPageAsync(int start, int size, IReadOnlyList<int>? indices, CancellationToken token) =>
        Task.Run(() =>
        {
            using var reader = open(token);
            var rows = new string?[size][];
            for (var offset = 0; offset < size;)
            {
                token.ThrowIfCancellationRequested();
                // Adjacent hits in a filtered view still need only one seek.
                var first = indices?[start + offset] ?? start + offset;
                var length = 1;
                while (offset + length < size && (indices == null || indices[start + offset + length] == first + length))
                    length++;
                var records = reader.ReadRecordsAt(first, length);
                if (records.Count != length)
                    throw new EndOfStreamException("XPT 文件已更改，请重新打开");
                foreach (var record in records)
                {
                    token.ThrowIfCancellationRequested();
                    rows[offset++] = FormatRow(record, columns);
                }
            }
            return rows;
        }, token);

    public Task<List<int>> FilterAsync(IReadOnlyDictionary<int, IReadOnlySet<string>> filters, CancellationToken token) =>
        Task.Run(() =>
        {
            var hits = new List<int>();
            Scan(filters, (index, _) => hits.Add(index), token);
            return hits;
        }, token);

    public Task<IReadOnlyList<string>> GetFilterValuesAsync(int column,
        IReadOnlyDictionary<int, IReadOnlySet<string>> filters, CancellationToken token) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Scan(filters, (_, record) => values.Add(FormatValue(record, columns[column]) ?? string.Empty), token);
            return values.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();
        }, token);

    private void Scan(IReadOnlyDictionary<int, IReadOnlySet<string>> filters, Action<int, IDataRecord> visit,
        CancellationToken token)
    {
        using var reader = open(token);
        var conditions = filters.Select(pair => (Name: columns[pair.Key], Values: pair.Value)).ToArray();
        var index = 0;
        while (reader.HasRecords)
        {
            token.ThrowIfCancellationRequested();
            var records = reader.GetRecords(128);
            if (records.Count == 0)
                break;
            foreach (var record in records)
            {
                token.ThrowIfCancellationRequested();
                var matches = true;
                foreach (var (name, values) in conditions)
                {
                    if (values.Contains(FormatValue(record, name) ?? string.Empty))
                        continue;
                    matches = false;
                    break;
                }
                if (matches)
                    visit(index, record);
                index++;
            }
        }
    }

    internal static string?[] FormatRow(IDataRecord record, IReadOnlyList<string> names)
    {
        var row = new string?[names.Count];
        for (var index = 0; index < names.Count; index++)
            row[index] = FormatValue(record, names[index]);
        return row;
    }

    private static string? FormatValue(IDataRecord record, string name)
    {
        var entry = record.GetValue(name);
        return entry?.HasValue == true ? entry.ToString() : null;
    }
}

public sealed class SdtmXptImportService(ILiteDatabase liteDatabase, ISqlSugarClient sqlSugar)
    : ISdtmXptImportService, IXptPreviewReader
{
    private const int BatchSize = 256;
    private static readonly string[] ValueLevelSuffixes = ["ORRES", "ORRESU", "STRESN", "STRESC", "STRESU"];
    private static readonly HashSet<string> EmptyCodeListVariables = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? _cachedCodeListVariables;
    private readonly object _codeListVariablesLock = new();

    public async Task<SdtmXptImportResult?> ImportAsync(
        ProjectFile file,
        SdtmXptImportOptions options,
        IProgress<SdtmXptImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return await Task.Run(() =>
        {
            var codeListVariables = options.IncludeCodeListVariables
                ? GetCodeListVariables()
                : EmptyCodeListVariables;
            return ImportCore(file, options, codeListVariables, progress, cancellationToken);
        }, cancellationToken);
    }

    private IReadOnlySet<string> GetCodeListVariables()
    {
        var cached = Volatile.Read(ref _cachedCodeListVariables);
        if (cached != null)
            return cached;

        lock (_codeListVariablesLock)
        {
            if (_cachedCodeListVariables != null)
                return _cachedCodeListVariables;

            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var isolatedClient = sqlSugar.CreateIsolatedClient();
            var settingDb = isolatedClient.GetConnection("setting");
            using var reader = settingDb.Ado.GetDataReader(
                "SELECT variable_name FROM variable_code_list WHERE variable_name IS NOT NULL");
            while (reader.Read())
            {
                if (!reader.IsDBNull(0))
                {
                    var name = reader.GetString(0);
                    if (!string.IsNullOrWhiteSpace(name))
                        set.Add(name);
                }
            }

            Volatile.Write(ref _cachedCodeListVariables, set);
            return set;
        }
    }

    public async Task<IReadOnlyList<string>> ReadDistinctValuesAsync(
        ProjectFile file,
        string variableName,
        CancellationToken cancellationToken = default)
    {
        return await Task.Run(
            () => ReadDistinctValuesCore(file, variableName, cancellationToken),
            cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, string?>> ReadDistinctValuesWithDecodedValuesAsync(
        ProjectFile file,
        string variableName,
        string decodedValueVariableName,
        CancellationToken cancellationToken = default)
    {
        return await Task.Run(
            () => ReadDistinctValuesWithDecodedValuesCore(
                file,
                variableName,
                decodedValueVariableName,
                cancellationToken),
            cancellationToken);
    }

    Task<XptPreview?> IXptPreviewReader.OpenPreviewAsync(ProjectFile file, CancellationToken cancellationToken) =>
        Task.Run<XptPreview?>(() =>
        {
            using var reader = TryOpenDataSource(file, new DataEntryFactory(), cancellationToken);
            if (reader is null)
                return null;

            var columns = reader.GetVariables().Select(name => name.ToUpperInvariant()).ToArray();
            return new XptPreview(columns, reader.GetObservationCount(),
                token => OpenDataSource(file, new DataEntryFactory(), token));
        }, cancellationToken);

    public async Task<SdtmXptDataResult?> ReadDataAsync(
        ProjectFile file,
        CancellationToken cancellationToken = default)
    {
        return await Task.Run(
            () => ReadDataCore(file, cancellationToken),
            cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, SdtmXptValueLevelDimension>?> ReadValueLevelDimensionsAsync(
        ProjectFile file,
        IReadOnlyList<SdtmXptValueLevelDimensionRequest> requests,
        CancellationToken cancellationToken = default)
    {
        return await Task.Run(
            () => ReadValueLevelDimensionsCore(file, requests, cancellationToken),
            cancellationToken);
    }

    private IReadOnlyDictionary<string, SdtmXptValueLevelDimension>? ReadValueLevelDimensionsCore(
        ProjectFile file,
        IReadOnlyList<SdtmXptValueLevelDimensionRequest> requests,
        CancellationToken cancellationToken)
    {
        var factory = new DataEntryFactory();
        using var dataSource = TryOpenDataSource(file, factory, cancellationToken);
        if (dataSource is null)
            return null;
        dataSource.GetVariables();
        var matcher = new ValueLevelMatcher(dataSource.Details.Variables, requests, factory, cancellationToken);

        while (dataSource.HasRecords)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var records = dataSource.GetRecords(BatchSize);
            if (records.Count == 0)
                break;

            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                matcher.Add(record);
            }
        }

        return matcher.Build();
    }

    private SdtmXptDataResult? ReadDataCore(
        ProjectFile file,
        CancellationToken cancellationToken)
    {
        using var dataSource = TryOpenDataSource(file, new DataEntryFactory(), cancellationToken);
        if (dataSource is null)
            return null;
        var columns = dataSource.GetVariables().Select(name => name.ToUpperInvariant()).ToArray();
        var rows = new List<IReadOnlyList<string?>>();
        while (dataSource.HasRecords)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var records = dataSource.GetRecords(BatchSize);
            if (records.Count == 0)
                break;

            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                rows.Add(XptPreview.FormatRow(record, columns));
            }
        }

        return new SdtmXptDataResult(columns, rows);
    }

    private IReadOnlyList<string> ReadDistinctValuesCore(
        ProjectFile file,
        string variableName,
        CancellationToken cancellationToken)
    {
        var factory = new DataEntryFactory();
        using var dataSource = TryOpenDataSource(file, factory, cancellationToken);
        if (dataSource is null)
            return [];
        var sourceVariableName = dataSource.GetVariables()
            .FirstOrDefault(name => string.Equals(name, variableName, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(sourceVariableName))
            return [];

        var values = new HashSet<string>(StringComparer.Ordinal);
        while (dataSource.HasRecords)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var records = dataSource.GetRecords(BatchSize);
            if (records.Count == 0)
                break;

            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = record.GetValue(sourceVariableName);
                if (entry?.HasValue != true)
                    continue;

                var value = entry.ToString();
                if (!string.IsNullOrWhiteSpace(value))
                    values.Add(value);
            }
        }

        return values.OrderBy(value => value, StringComparer.Ordinal).ToList();
    }

    private IReadOnlyDictionary<string, string?> ReadDistinctValuesWithDecodedValuesCore(
        ProjectFile file,
        string variableName,
        string decodedValueVariableName,
        CancellationToken cancellationToken)
    {
        var factory = new DataEntryFactory();
        using var dataSource = TryOpenDataSource(file, factory, cancellationToken);
        if (dataSource is null)
            return new Dictionary<string, string?>(StringComparer.Ordinal);
        var variables = dataSource.GetVariables().ToList();
        var sourceVariableName = variables.FirstOrDefault(name =>
            string.Equals(name, variableName, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(sourceVariableName))
            return new Dictionary<string, string?>(StringComparer.Ordinal);

        var sourceDecodedValueVariableName = string.Equals(
            decodedValueVariableName,
            sourceVariableName,
            StringComparison.OrdinalIgnoreCase)
            ? null
            : variables.FirstOrDefault(name =>
                string.Equals(name, decodedValueVariableName, StringComparison.OrdinalIgnoreCase));
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        while (dataSource.HasRecords)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var records = dataSource.GetRecords(BatchSize);
            if (records.Count == 0)
                break;

            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var valueEntry = record.GetValue(sourceVariableName);
                if (valueEntry?.HasValue != true)
                    continue;

                var value = valueEntry.ToString();
                if (string.IsNullOrWhiteSpace(value))
                    continue;

                var decodedValueEntry = sourceDecodedValueVariableName == null
                    ? null
                    : record.GetValue(sourceDecodedValueVariableName);
                var decodedValue = decodedValueEntry?.HasValue == true
                    ? decodedValueEntry.ToString()
                    : null;
                if (!values.TryGetValue(value, out var existingDecodedValue) ||
                    (string.IsNullOrWhiteSpace(existingDecodedValue) && !string.IsNullOrWhiteSpace(decodedValue)))
                {
                    values[value] = decodedValue;
                }
            }
        }

        return values
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
    }

    private SdtmXptImportResult? ImportCore(
        ProjectFile file,
        SdtmXptImportOptions options,
        IReadOnlySet<string> codeListVariables,
        IProgress<SdtmXptImportProgress>? progress,
        CancellationToken cancellationToken)
    {
        var factory = new DataEntryFactory();
        long bytesRead = 0;
        using var dataSource = TryOpenDataSource(file, factory, cancellationToken,
            progress == null ? null : position => bytesRead = Math.Max(bytesRead, position));
        if (dataSource is null)
            return null;
        var name = dataSource.Name;
        var variableNames = dataSource.GetVariables().Select(name => name.ToUpperInvariant()).ToList();
        var requestedDistinct = options.DistinctVariableNames?.ToHashSet(StringComparer.OrdinalIgnoreCase)
                                ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (options.IncludeCodeListVariables)
        {
            foreach (var variableName in variableNames.Where(codeListVariables.Contains))
                requestedDistinct.Add(variableName);
        }

        var states = variableNames.ToDictionary(
            variableName => variableName,
            variableName => new VariableState(
                variableName,
                (string?)dataSource.GetVariableProperty(variableName, VariableProperty.Label),
                (string?)dataSource.GetVariableProperty(variableName, VariableProperty.Format),
                string.Equals(
                    (string?)dataSource.GetVariableProperty(variableName, VariableProperty.Type),
                    "Char",
                    StringComparison.OrdinalIgnoreCase),
                Convert.ToInt32(dataSource.GetVariableProperty(variableName, VariableProperty.Order) ?? 0),
                Convert.ToInt32(dataSource.GetVariableProperty(variableName, VariableProperty.Length) ?? 0),
                requestedDistinct.Contains(variableName)),
            StringComparer.OrdinalIgnoreCase);
        var valueLevelAccumulator = options.CollectValueLevelKeys
            ? new ValueLevelAccumulator(name, variableNames)
            : null;

        long recordCount = 0;
        var lastReportedPercentage = -1;
        var progressStopwatch = Stopwatch.StartNew();
        var lastReportMs = -1000L;
        ReportProgress(file.FileName, recordCount, bytesRead, file.Size, progress);
        while (dataSource.HasRecords)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var records = dataSource.GetRecords(BatchSize);
            if (records.Count == 0)
                break;

            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var state in states.Values)
                    state.Add(record.GetValue(state.Name), factory);
                valueLevelAccumulator?.Add(record);
                recordCount++;
            }

            if (progress != null)
            {
                var currentPercentage = file.Size > 0
                    ? (int)Math.Clamp(bytesRead * 100L / file.Size, 0, 100)
                    : 0;
                var elapsedMs = progressStopwatch.ElapsedMilliseconds;
                if (currentPercentage != lastReportedPercentage || elapsedMs - lastReportMs >= 100)
                {
                    lastReportedPercentage = currentPercentage;
                    lastReportMs = elapsedMs;
                    ReportProgress(file.FileName, recordCount, bytesRead, file.Size, progress);
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        ReportProgress(file.FileName, recordCount, file.Size, file.Size, progress);
        return new SdtmXptImportResult(
            name,
            dataSource.Details.GetString("DatasetLabel"),
            recordCount,
            states.Values
                .OrderBy(state => state.Order)
                .ToDictionary(state => state.Name, state => state.Build(), StringComparer.OrdinalIgnoreCase),
            valueLevelAccumulator?.Build() ?? []);
    }

    private SasTransportDataSource? TryOpenDataSource(
        ProjectFile file,
        DataEntryFactory factory,
        CancellationToken cancellationToken,
        Action<long>? reportPosition = null)
    {
        var storageId = file.StorageId.ToString();
        var options = SourceOptions.FromFile(file.FileName, type: SourceType.SasTransport);
        var initialStream = LiteDbFileStorage.TryOpenRead(liteDatabase, storageId, cancellationToken, reportPosition);
        if (initialStream is null)
            return null;

        var consumedInitial = false;
        try
        {
            return new SasTransportDataSource(options, factory, () =>
            {
                if (!consumedInitial)
                {
                    consumedInitial = true;
                    return initialStream;
                }
                return LiteDbFileStorage.OpenRead(liteDatabase, storageId, cancellationToken, reportPosition);
            });
        }
        catch
        {
            if (!consumedInitial)
                initialStream.Dispose();
            throw;
        }
    }

    private SasTransportDataSource OpenDataSource(
        ProjectFile file,
        DataEntryFactory factory,
        CancellationToken cancellationToken,
        Action<long>? reportPosition = null)
    {
        var storageId = file.StorageId.ToString();
        var options = SourceOptions.FromFile(file.FileName, type: SourceType.SasTransport);
        return new SasTransportDataSource(options, factory,
            () => LiteDbFileStorage.OpenRead(liteDatabase, storageId, cancellationToken, reportPosition));
    }

    private static void ReportProgress(
        string fileName,
        long recordCount,
        long bytesRead,
        long bytesTotal,
        IProgress<SdtmXptImportProgress>? progress)
    {
        progress?.Report(new SdtmXptImportProgress(fileName, recordCount, bytesRead, bytesTotal));
    }

    private enum DtcType { DateTime, PartialDateTime, IncompleteDateTime }

    private static DtcType? ObserveDtcType(DtcType? observedType, DataEntry entry, string normalizedValue)
    {
        if (observedType == DtcType.IncompleteDateTime ||
            (entry.TemporalValue ?? CdiscDateTime.Parse(normalizedValue)) is not { } dateTime)
            return observedType;

        if (dateTime.IsIncomplete)
            return DtcType.IncompleteDateTime;

        if (dateTime.DayOfMonth is null || (dateTime.Hour is not null && dateTime.Minute is null))
            return DtcType.PartialDateTime;

        return observedType ?? DtcType.DateTime;
    }

    private static string? GetDtcDataType(DtcType? type) => type switch
    {
        DtcType.DateTime => "datetime",
        DtcType.PartialDateTime => "partialDatetime",
        DtcType.IncompleteDateTime => "incompleteDatetime",
        _ => null
    };

    // One plan per XPT scan. Groups are OR alternatives, conditions in each group are ANDed.
    internal sealed class ValueLevelMatcher
    {
        private readonly DataEntryFactory _factory;
        private readonly List<ValueLevelDimensionState> _states = [];
        private readonly Dictionary<Column, Dictionary<string, List<Group>>> _indexes = [];
        private readonly List<Group> _fallback = [];
        private long _row;

        public ValueLevelMatcher(IReadOnlyList<VariableDetails> variables,
            IReadOnlyList<SdtmXptValueLevelDimensionRequest> requests, DataEntryFactory factory,
            CancellationToken cancellationToken = default)
        {
            _factory = factory;
            var metadata = variables.ToDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase);
            var columns = new Dictionary<string, Column>(StringComparer.OrdinalIgnoreCase);
            var groups = new List<Group>();
            var frequencies = new Dictionary<Column, Dictionary<string, int>>();
            foreach (var request in requests)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(request.VariableName) ||
                    !metadata.TryGetValue(request.VariableName, out var variable))
                    continue;

                var state = new ValueLevelDimensionState(request.Key, variable.Name,
                    string.Equals(variable.Type, "Char", StringComparison.OrdinalIgnoreCase), variable.Length ?? 0);
                _states.Add(state);
                var target = Bind(variable.Name);
                foreach (var group in request.OrGroups)
                {
                    var conditions = new List<Condition>(group.Count);
                    foreach (var comparison in group)
                    {
                        var column = Bind(comparison.VariableName);
                        var condition = new Condition(column, comparison);
                        conditions.Add(condition);
                        if (!condition.CanIndex)
                            continue;

                        if (!frequencies.TryGetValue(column, out var counts))
                            frequencies[column] = counts = new(StringComparer.OrdinalIgnoreCase);
                        foreach (var value in condition.Values!)
                            counts[value] = counts.GetValueOrDefault(value) + 1;
                    }
                    groups.Add(new Group(state, target, conditions));
                }
            }

            // CAT often precedes TESTCD but is shared by most requests. Pick the least
            // shared EQ/IN per group, without expanding products of multiple IN lists.
            foreach (var group in groups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var anchor = group.Conditions.Where(c => c.CanIndex)
                    .MinBy(c => c.Values!.Sum(value => (long)frequencies[c.Column][value]));
                if (anchor == null)
                {
                    _fallback.Add(group);
                    continue;
                }

                group.Conditions.Remove(anchor);
                if (!_indexes.TryGetValue(anchor.Column, out var index))
                    _indexes[anchor.Column] = index = new(StringComparer.OrdinalIgnoreCase);
                foreach (var value in anchor.Values!)
                {
                    if (!index.TryGetValue(value, out var candidates))
                        index[value] = candidates = [];
                    candidates.Add(group);
                }
            }

            Column Bind(string name)
            {
                if (!columns.TryGetValue(name, out var column))
                    columns[name] = column = new Column(name);
                return column;
            }
        }

        public void Add(IDataRecord record)
        {
            _row++;
            foreach (var (column, index) in _indexes)
            {
                column.Read(record, _row);
                if (column.Text != null && index.TryGetValue(column.Text, out var candidates))
                    Match(record, candidates);
            }
            Match(record, _fallback);
        }

        private void Match(IDataRecord record, List<Group> candidates)
        {
            foreach (var group in candidates)
            {
                var state = group.State;
                if (state.LastMatchedRow == _row || !group.Matches(record, _row))
                    continue;

                state.LastMatchedRow = _row;
                state.Add(group.Target.Read(record, _row), _factory);
            }
        }

        public IReadOnlyDictionary<string, SdtmXptValueLevelDimension> Build() =>
            _states.ToDictionary(state => state.Key, state => state.Build(), StringComparer.Ordinal);

        private sealed record Group(ValueLevelDimensionState State, Column Target, List<Condition> Conditions)
        {
            public bool Matches(IDataRecord record, long row)
            {
                foreach (var condition in Conditions)
                    if (!condition.Matches(record, row))
                        return false;
                return true;
            }
        }

        // Use the scan ordinal, not record.Id. No per-row dictionary or full cache clear.
        private sealed class Column(string name)
        {
            private long _row;
            private DataEntry? _entry;
            public string? Text { get; private set; }
            public bool NeedsNumber { get; set; }
            public decimal? Number { get; private set; }

            public DataEntry? Read(IDataRecord record, long row)
            {
                if (_row != row)
                {
                    _row = row;
                    _entry = record.DefinesVariable(name) ? record.GetValue(name) : null;
                    var text = _entry?.HasValue == true ? _entry.ToString().Trim() : null;
                    Text = string.IsNullOrEmpty(text) ? null : text;
                    if (NeedsNumber)
                        Number = ParseNumber(Text);
                }
                return _entry;
            }
        }

        private static decimal? ParseNumber(string? text) =>
            decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

        private sealed class Condition
        {
            private readonly string _op;
            private readonly string? _bound;
            private readonly decimal? _number;
            public Column Column { get; }
            public HashSet<string>? Values { get; }
            public bool CanIndex => _op is "EQ" or "IN";

            public Condition(Column column, SdtmXptWhereClauseComparison comparison)
            {
                Column = column;
                _op = comparison.Comparator.Replace(" ", string.Empty).ToUpperInvariant();
                if (_op is "EQ" or "IN" or "NE" or "NOTIN")
                {
                    Values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var value in comparison.Values)
                        if (value != null)
                            Values.Add(value);
                }
                else if (_op is "LT" or "LE" or "GT" or "GE")
                {
                    _bound = comparison.Values.FirstOrDefault();
                    _number = ParseNumber(_bound);
                    column.NeedsNumber |= _number.HasValue;
                }
            }

            public bool Matches(IDataRecord record, long row)
            {
                Column.Read(record, row);
                var actual = Column.Text;
                return _op switch
                {
                    "EQ" or "IN" => actual != null && Values!.Contains(actual),
                    "NE" or "NOTIN" => actual == null || !Values!.Contains(actual),
                    "ISNULL" => actual == null,
                    "ISNOTNULL" => actual != null,
                    "LT" or "LE" or "GT" or "GE" => CompareOrdered(actual),
                    _ => false
                };
            }

            private bool CompareOrdered(string? actual)
            {
                if (actual == null || _bound == null)
                    return false;

                var comparison = _number is decimal expected && Column.Number is decimal number
                    ? number.CompareTo(expected)
                    : string.Compare(actual, _bound, StringComparison.OrdinalIgnoreCase);
                return _op switch
                {
                    "LT" => comparison < 0,
                    "LE" => comparison <= 0,
                    "GT" => comparison > 0,
                    "GE" => comparison >= 0,
                    _ => false
                };
            }
        }
    }

    private sealed class ValueLevelDimensionState(
        string key,
        string variableName,
        bool isCharacter,
        int physicalLength)
    {
        private readonly bool _isDtc = variableName.EndsWith("DTC", StringComparison.OrdinalIgnoreCase);
        private DataType? _minimumType;
        private DtcType? _dtcType;
        private int _maximumIntegerDigits;
        private int _maximumDecimalDigits;
        private int _maximumTextLength;
        private bool _sawRecord;
        private bool _hasValue;
        private bool _hasNonNumeric;

        public string Key { get; } = key;
        public long LastMatchedRow { get; set; }

        public void Add(DataEntry? entry, DataEntryFactory factory)
        {
            _sawRecord = true;
            var value = entry?.ToString() ?? string.Empty;
            if (!_isDtc)
            {
                var inferredType = factory.Create(value).DataType;
                if (_minimumType == null || inferredType < _minimumType)
                    _minimumType = inferredType;
            }

            if (entry?.HasValue != true)
                return;

            var normalizedValue = value.Trim();
            if (normalizedValue.Length == 0)
                return;

            if (_isDtc)
                _dtcType = ObserveDtcType(_dtcType, entry!, normalizedValue);

            var isDate = _isDtc;
            var strippedValue = normalizedValue;
            var hasComparisonPrefix = isCharacter && TryStripComparisonPrefix(normalizedValue, out strippedValue);
            var numericCandidate = hasComparisonPrefix ? strippedValue : normalizedValue;
            string normalizedNumeric = numericCandidate;
            var parsedNumeric = !isDate &&
                                !hasComparisonPrefix &&
                                TryNormalizeNumeric(numericCandidate, out normalizedNumeric);
            if (!parsedNumeric)
                _hasNonNumeric = true;

            var observedValue = parsedNumeric
                ? isCharacter && IsPlainDecimal(numericCandidate) ? numericCandidate : normalizedNumeric
                : isCharacter
                    ? value
                    : isDate
                        ? normalizedValue
                        : numericCandidate;
            if (observedValue.Length == 0)
                return;

            _hasValue = true;
            _maximumTextLength = Math.Max(_maximumTextLength, observedValue.Length);
            if (!parsedNumeric)
                return;

            var decimalPoint = observedValue.IndexOf('.');
            var integerPart = decimalPoint >= 0 ? observedValue[..decimalPoint] : observedValue;
            var decimalPart = decimalPoint >= 0 ? observedValue[(decimalPoint + 1)..] : string.Empty;
            _maximumIntegerDigits = Math.Max(_maximumIntegerDigits, integerPart.TrimStart('-', '+').Length);
            _maximumDecimalDigits = Math.Max(_maximumDecimalDigits, decimalPart.Length);
        }

        public SdtmXptValueLevelDimension Build()
        {
            var allNumeric = _hasValue && !_hasNonNumeric;
            var dataType = _isDtc
                ? GetDtcDataType(_dtcType) ?? "datetime"
                : isCharacter
                    ? !_hasValue
                        ? "text"
                        : allNumeric && _maximumDecimalDigits > 0
                            ? "float"
                            : allNumeric
                                ? "integer"
                                : "text"
                    : !_sawRecord
                        ? null
                        : _hasValue
                            ? _minimumType?.ToString().ToLowerInvariant()
                            : "integer";
            int? length = dataType switch
            {
                "integer" => isCharacter ? Math.Max(_maximumIntegerDigits, 1) : physicalLength,
                "float" => _hasValue ? _maximumIntegerDigits + _maximumDecimalDigits : null,
                "text" => _hasValue ? _maximumTextLength : 1,
                _ => null
            };
            return new SdtmXptValueLevelDimension(
                dataType,
                length,
                dataType == "float" ? _maximumDecimalDigits : null);
        }

        private static bool TryNormalizeNumeric(string value, out string normalized)
        {
            normalized = value;
            if (!decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var numericValue))
                return false;

            const int maximumUsefulDecimalDigits = 6;
            numericValue = decimal.Round(numericValue, maximumUsefulDecimalDigits, MidpointRounding.AwayFromZero);
            normalized = numericValue.ToString("G29", CultureInfo.InvariantCulture);
            return true;
        }

        private static bool TryStripComparisonPrefix(string value, out string stripped)
        {
            var trimmed = value.Trim();
            string[] prefixes = ["<=", ">=", "=<", "=>", "<", ">", "≤", "≥", "＜", "＞", "≦", "≧"];
            int best = -1;
            foreach (var prefix in prefixes)
            {
                if (trimmed.StartsWith(prefix, StringComparison.Ordinal) && prefix.Length > best)
                    best = prefix.Length;
            }

            if (best < 0)
            {
                stripped = trimmed;
                return false;
            }

            stripped = trimmed[best..].Trim();
            return true;
        }


        private static bool IsPlainDecimal(string value)
        {
            return System.Text.RegularExpressions.Regex.IsMatch(value, @"^[+-]?\d+(\.\d+)?$");
        }
    }

    private sealed class VariableState(
        string name,
        string? label,
        string? format,
        bool isCharacter,
        int order,
        int physicalLength,
        bool collectDistinct)
    {
        private readonly HashSet<string> _distinctIndex = new(StringComparer.Ordinal);
        private readonly List<string> _distinctValues = [];
        private readonly bool _isDtc = name.EndsWith("DTC", StringComparison.OrdinalIgnoreCase);
        private DataType? _minimumType;
        private DtcType? _dtcType;
        private int _maximumIntegerDigits;
        private int _maximumDecimalDigits;
        private int _maximumTextLength;
        private bool _sawRecord;
        private bool _hasValue;

        public string Name { get; } = name;
        public int Order { get; } = order;

        public void Add(DataEntry entry, DataEntryFactory factory)
        {
            _sawRecord = true;
            var value = entry.ToString();
            if (!_isDtc)
            {
                var inferredType = factory.Create(value).DataType;
                if (_minimumType == null || inferredType < _minimumType)
                    _minimumType = inferredType;
            }

            if (!entry.HasValue)
                return;

            var normalizedValue = value.Trim();
            if (normalizedValue.Length == 0)
                return;

            if (_isDtc)
                _dtcType = ObserveDtcType(_dtcType, entry, normalizedValue);

            var observedValue = isCharacter
                ? value
                : _isDtc
                    ? normalizedValue
                    : NormalizeNumericValue(normalizedValue);
            if (observedValue.Length == 0)
                return;

            _hasValue = true;
            _maximumTextLength = Math.Max(_maximumTextLength, observedValue.Length);
            if (collectDistinct && _distinctIndex.Add(observedValue))
                _distinctValues.Add(observedValue);

            var decimalPoint = observedValue.IndexOf('.');
            var integerPart = decimalPoint >= 0
                ? observedValue[..decimalPoint]
                : observedValue;
            var decimalPart = decimalPoint >= 0
                ? observedValue[(decimalPoint + 1)..]
                : string.Empty;
            _maximumIntegerDigits = Math.Max(
                _maximumIntegerDigits,
                integerPart.TrimStart('-', '+').Length);
            _maximumDecimalDigits = Math.Max(_maximumDecimalDigits, decimalPart.Length);
        }

        private static string NormalizeNumericValue(string value)
        {
            if (!decimal.TryParse(
                    value,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var numericValue))
            {
                return value;
            }

            const int maximumUsefulDecimalDigits = 6;
            numericValue = decimal.Round(
                numericValue,
                maximumUsefulDecimalDigits,
                MidpointRounding.AwayFromZero);
            return numericValue.ToString("G29", CultureInfo.InvariantCulture);
        }

        public SdtmXptVariable Build()
        {
            var dataType = _isDtc
                ? GetDtcDataType(_dtcType) ?? "datetime"
                : isCharacter
                    ? "text"
                    : !_sawRecord
                        ? null
                        : _hasValue
                            ? _minimumType?.ToString().ToLowerInvariant()
                            : "integer";
            int? length = dataType switch
            {
                "integer" => physicalLength,
                "float" => _hasValue
                    ? _maximumIntegerDigits + _maximumDecimalDigits
                    : null,
                "text" => _hasValue ? _maximumTextLength : 1,
                _ => null
            };
            return new SdtmXptVariable(
                Name,
                label,
                format,
                Order,
                dataType,
                dataType == "float" ? _maximumDecimalDigits : null,
                length,
                _hasValue,
                _distinctValues);
        }
    }

    private sealed class ValueLevelAccumulator
    {
        private readonly string _datasetName;
        private readonly HashSet<string> _variableNames;
        private readonly Dictionary<string, string> _contexts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, SuppState> _suppStates = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, TsState> _tsStates = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _tsStateOrder = [];
        private readonly List<string> _tsValueNames;

        public ValueLevelAccumulator(string datasetName, IEnumerable<string> variableNames)
        {
            _datasetName = datasetName;
            _variableNames = variableNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
            _tsValueNames = _variableNames
                .Where(IsTsValueVariable)
                .OrderBy(GetTsValueVariableOrder)
                .ToList();
        }

        public void Add(IDataRecord record)
        {
            if (_datasetName.StartsWith("SUPP", StringComparison.OrdinalIgnoreCase))
            {
                AddSupplemental(record);
                return;
            }

            if (_datasetName.Equals("TS", StringComparison.OrdinalIgnoreCase))
            {
                AddTrialSummary(record);
                return;
            }

            var testCodeName = $"{_datasetName}TESTCD";
            var testCode = GetValue(record, testCodeName);
            if (string.IsNullOrWhiteSpace(testCode))
                return;

            var categoryName = $"{_datasetName}CAT";
            var subcategoryName = $"{_datasetName}SCAT";
            var whereClause = BuildWhereClause(
                testCodeName,
                testCode,
                _variableNames.Contains(categoryName) ? categoryName : null,
                GetValue(record, categoryName),
                _variableNames.Contains(subcategoryName) ? subcategoryName : null,
                GetValue(record, subcategoryName));
            _contexts.TryAdd(whereClause, GetValue(record, $"{_datasetName}TEST") ?? testCode);
        }

        public IReadOnlyList<SdtmXptValueLevelKey> Build()
        {
            if (_datasetName.StartsWith("SUPP", StringComparison.OrdinalIgnoreCase))
            {
                return _suppStates
                    .OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(item => item.Value.Build(item.Key))
                    .ToList();
            }

            if (_datasetName.Equals("TS", StringComparison.OrdinalIgnoreCase))
                return _tsStateOrder.Select(key => _tsStates[key].Build()).ToList();

            List<SdtmXptValueLevelKey> result = [];
            foreach (var suffix in ValueLevelSuffixes)
            {
                var variableName = $"{_datasetName}{suffix}";
                if (!_variableNames.Contains(variableName))
                    continue;
                result.AddRange(_contexts.Select(context => new SdtmXptValueLevelKey(
                    variableName,
                    context.Key,
                    context.Value)));
            }
            return result;
        }

        private void AddSupplemental(IDataRecord record)
        {
            var qualifierName = GetValue(record, "QNAM");
            if (string.IsNullOrWhiteSpace(qualifierName))
                return;

            if (!_suppStates.TryGetValue(qualifierName, out var state))
            {
                state = new SuppState(GetValue(record, "QLABEL") ?? qualifierName);
                _suppStates[qualifierName] = state;
            }
            state.Add(GetValue(record, "QVAL"));
        }

        private void AddTrialSummary(IDataRecord record)
        {
            var parameterCode = GetValue(record, "TSPARMCD");
            if (string.IsNullOrWhiteSpace(parameterCode))
                return;

            var label = GetValue(record, "TSPARM") ?? parameterCode;
            var vocabularyReference = GetValue(record, "TSVCDREF");
            foreach (var variableName in _tsValueNames)
            {
                var value = GetValue(record, variableName);
                if (string.IsNullOrWhiteSpace(value))
                    continue;

                var key = $"{variableName}\u001f{parameterCode}";
                if (!_tsStates.TryGetValue(key, out var state))
                {
                    state = new TsState(variableName, parameterCode, label, vocabularyReference);
                    _tsStates[key] = state;
                    _tsStateOrder.Add(key);
                }
                state.Add(value);
            }
        }

        private static string? GetValue(IDataRecord record, string variableName)
        {
            if (!record.DefinesVariable(variableName))
                return null;

            var entry = record.GetValue(variableName);
            return entry.HasValue ? entry.ToString().Trim() : null;
        }

        private static string BuildWhereClause(
            string testCodeName,
            string testCode,
            string? categoryName,
            string? category,
            string? subcategoryName,
            string? subcategory)
        {
            List<string> parts = [];
            if (!string.IsNullOrWhiteSpace(categoryName) && !string.IsNullOrWhiteSpace(category))
                parts.Add($"{categoryName} EQ {category}");
            if (!string.IsNullOrWhiteSpace(subcategoryName) && !string.IsNullOrWhiteSpace(subcategory))
                parts.Add($"{subcategoryName} EQ {subcategory}");
            parts.Add($"{testCodeName} EQ {testCode}");
            return string.Join(" and ", parts);
        }

        private static bool IsTsValueVariable(string variableName)
        {
            return variableName.StartsWith("TSVAL", StringComparison.OrdinalIgnoreCase)
                   && (variableName.Length == 5 || variableName[5..].All(char.IsDigit));
        }

        private static int GetTsValueVariableOrder(string variableName)
        {
            return variableName.Length == 5 || !int.TryParse(variableName[5..], out var order) ? 0 : order;
        }
    }

    private sealed class SuppState(string label)
    {
        private readonly ValueMetadataAccumulator _metadata = new();

        public void Add(string? value) => _metadata.Add(value);

        public SdtmXptValueLevelKey Build(string qualifierName)
        {
            var metadata = _metadata.Build();
            return new SdtmXptValueLevelKey(
                "QVAL",
                $"QNAM EQ {qualifierName}",
                label,
                qualifierName,
                metadata.DataType,
                metadata.Length,
                metadata.SignificantDigits,
                metadata.Format);
        }
    }

    private sealed class TsState(
        string variableName,
        string parameterCode,
        string label,
        string? vocabularyReference)
    {
        private readonly ValueMetadataAccumulator _metadata = new();

        public void Add(string value) => _metadata.Add(value);

        public SdtmXptValueLevelKey Build()
        {
            var metadata = _metadata.Build();
            return new SdtmXptValueLevelKey(
                variableName,
                $"TSPARMCD EQ {parameterCode}",
                label,
                parameterCode,
                metadata.DataType,
                metadata.Length,
                metadata.SignificantDigits,
                metadata.Format,
                vocabularyReference);
        }
    }

    private sealed class ValueMetadataAccumulator
    {
        private bool _hasValues;
        private bool _hasText;
        private bool _hasDateTime;
        private bool _hasFloat;
        private int _maximumLength;
        private int _maximumDigits;
        private int _maximumFormatWidth;

        public void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;

            _hasValues = true;
            var normalized = value.Trim();
            _maximumFormatWidth = Math.Max(_maximumFormatWidth, normalized.Length);
            if (Regex.IsMatch(normalized, "^\\d{4}-\\d{2}-\\d{2}(?:T\\d{2}:\\d{2}(?::\\d{2})?)?$"))
            {
                _hasDateTime = true;
                return;
            }

            if (Regex.IsMatch(normalized, "^-?\\d+$"))
            {
                _maximumLength = Math.Max(_maximumLength, normalized.TrimStart('-').Length);
                return;
            }

            if (Regex.IsMatch(normalized, "^-?\\d+\\.\\d+$"))
            {
                _hasFloat = true;
                var unsignedValue = normalized.TrimStart('-');
                var decimalPart = unsignedValue[(unsignedValue.IndexOf('.') + 1)..];
                _maximumLength = Math.Max(_maximumLength, unsignedValue.Length);
                var digits = decimalPart.TrimEnd('0').Length;
                _maximumDigits = Math.Max(_maximumDigits, digits == 0 ? decimalPart.Length : digits);
                return;
            }

            _hasText = true;
            _maximumLength = Math.Max(_maximumLength, normalized.Length);
        }

        public ValueMetadata Build()
        {
            if (!_hasValues)
                return new ValueMetadata("text", 1, null, null);

            var dataType = _hasText ? "text" : _hasDateTime ? "datetime" : _hasFloat ? "float" : "integer";
            return new ValueMetadata(
                dataType,
                dataType == "datetime" || _maximumLength == 0 ? null : _maximumLength,
                _maximumDigits == 0 ? null : _maximumDigits,
                dataType == "datetime" || _maximumFormatWidth == 0 ? null : $"${_maximumFormatWidth}");
        }
    }

    private sealed record ValueMetadata(string DataType, int? Length, int? SignificantDigits, string? Format);
}

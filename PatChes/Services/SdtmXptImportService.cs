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

public sealed class SdtmXptImportService(ILiteDatabase liteDatabase, ISqlSugarClient sqlSugar)
    : ISdtmXptImportService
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
        if (!liteDatabase.FileStorage.Exists(file.StorageId.ToString()))
            return null;

        var factory = new DataEntryFactory();
        using var dataSource = OpenDataSource(file, factory, cancellationToken);
        var variableNames = dataSource.GetVariables().ToList();
        var states = new List<ValueLevelDimensionState>();
        foreach (var request in requests)
        {
            var sourceVariableName = variableNames.FirstOrDefault(name =>
                string.Equals(name, request.VariableName, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrWhiteSpace(sourceVariableName))
                continue;

            states.Add(new ValueLevelDimensionState(
                request.Key,
                sourceVariableName,
                string.Equals(
                    (string?)dataSource.GetVariableProperty(sourceVariableName, VariableProperty.Type),
                    "Char",
                    StringComparison.OrdinalIgnoreCase),
                Convert.ToInt32(dataSource.GetVariableProperty(sourceVariableName, VariableProperty.Length) ?? 0),
                request.OrGroups));
        }

        while (dataSource.HasRecords)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var records = dataSource.GetRecords(BatchSize);
            if (records.Count == 0)
                break;

            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var state in states)
                {
                    if (!state.Matches(record))
                        continue;

                    state.Add(
                        record.DefinesVariable(state.VariableName) ? record.GetValue(state.VariableName) : null,
                        factory);
                }
            }
        }

        return states.ToDictionary(state => state.Key, state => state.Build(), StringComparer.Ordinal);
    }

    private SdtmXptDataResult? ReadDataCore(
        ProjectFile file,
        CancellationToken cancellationToken)
    {
        if (!liteDatabase.FileStorage.Exists(file.StorageId.ToString()))
            return null;

        using var dataSource = OpenDataSource(file, new DataEntryFactory(), cancellationToken);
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
                var row = new string?[columns.Length];
                for (var index = 0; index < columns.Length; index++)
                {
                    var entry = record.GetValue(columns[index]);
                    row[index] = entry?.HasValue == true ? entry.ToString() : null;
                }
                rows.Add(row);
            }
        }

        return new SdtmXptDataResult(columns, rows);
    }

    private IReadOnlyList<string> ReadDistinctValuesCore(
        ProjectFile file,
        string variableName,
        CancellationToken cancellationToken)
    {
        if (!liteDatabase.FileStorage.Exists(file.StorageId.ToString()))
            return [];

        var factory = new DataEntryFactory();
        using var dataSource = OpenDataSource(file, factory, cancellationToken);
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
        if (!liteDatabase.FileStorage.Exists(file.StorageId.ToString()))
            return new Dictionary<string, string?>(StringComparer.Ordinal);

        var factory = new DataEntryFactory();
        using var dataSource = OpenDataSource(file, factory, cancellationToken);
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
        if (!liteDatabase.FileStorage.Exists(file.StorageId.ToString()))
            return null;

        var factory = new DataEntryFactory();
        long bytesRead = 0;
        using var dataSource = OpenDataSource(file, factory, cancellationToken,
            progress == null ? null : position => bytesRead = Math.Max(bytesRead, position));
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

    private SasTransportDataSource OpenDataSource(
        ProjectFile file,
        DataEntryFactory factory,
        CancellationToken cancellationToken,
        Action<long>? reportPosition = null)
    {
        var storageId = file.StorageId.ToString();
        var options = SourceOptions.FromFile(file.FileName, type: SourceType.SasTransport);
        return new SasTransportDataSource(options, factory, () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stream = liteDatabase.FileStorage.OpenRead(storageId);
            return cancellationToken.CanBeCanceled || reportPosition != null
                ? new ImportReadStream(stream, cancellationToken, reportPosition)
                : stream;
        });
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

    private sealed class ValueLevelDimensionState(
        string key,
        string variableName,
        bool isCharacter,
        int physicalLength,
        IReadOnlyList<IReadOnlyList<SdtmXptWhereClauseComparison>> orGroups)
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
        public string VariableName { get; } = variableName;

        public bool Matches(IDataRecord record)
        {
            if (orGroups.Count == 0)
                return false;

            foreach (var group in orGroups)
            {
                if (group.All(comparison => Matches(record, comparison)))
                    return true;
            }

            return false;
        }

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

        private static bool Matches(IDataRecord record, SdtmXptWhereClauseComparison comparison)
        {
            var actual = GetTrimmedValue(record, comparison.VariableName);
            var comparator = comparison.Comparator.Replace(" ", string.Empty).ToUpperInvariant();
            var expected = comparison.Values;
            return comparator switch
            {
                "EQ" or "IN" => actual != null &&
                                expected.Any(value => string.Equals(actual, value, StringComparison.OrdinalIgnoreCase)),
                "NE" or "NOTIN" => actual == null ||
                                   expected.All(value => !string.Equals(actual, value, StringComparison.OrdinalIgnoreCase)),
                "ISNULL" => actual == null,
                "ISNOTNULL" => actual != null,
                "LT" or "LE" or "GT" or "GE" => CompareOrdered(actual, expected.FirstOrDefault(), comparator),
                _ => false
            };
        }

        private static bool CompareOrdered(string? actual, string? expected, string comparator)
        {
            if (actual == null || expected == null)
                return false;

            int comparison;
            if (decimal.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out var actualNumber) &&
                decimal.TryParse(expected, NumberStyles.Float, CultureInfo.InvariantCulture, out var expectedNumber))
            {
                comparison = actualNumber.CompareTo(expectedNumber);
            }
            else
            {
                comparison = string.Compare(actual, expected, StringComparison.OrdinalIgnoreCase);
            }

            return comparator switch
            {
                "LT" => comparison < 0,
                "LE" => comparison <= 0,
                "GT" => comparison > 0,
                "GE" => comparison >= 0,
                _ => false
            };
        }

        private static string? GetTrimmedValue(IDataRecord record, string variableName)
        {
            if (!record.DefinesVariable(variableName))
                return null;

            var entry = record.GetValue(variableName);
            if (entry?.HasValue != true)
                return null;

            var value = entry.ToString().Trim();
            return value.Length == 0 ? null : value;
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

    private sealed class ImportReadStream(
        Stream inner,
        CancellationToken cancellationToken,
        Action<long>? reportPosition) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = inner.Read(buffer, offset, count);
            reportPosition?.Invoke(inner.Position);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = inner.Read(buffer);
            reportPosition?.Invoke(inner.Position);
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }
}

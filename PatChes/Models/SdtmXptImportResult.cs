using System.Collections.Generic;

namespace PatChes.Models;

public sealed record SdtmXptImportOptions(
    IReadOnlyCollection<string>? DistinctVariableNames = null,
    bool IncludeCodeListVariables = false,
    bool CollectValueLevelKeys = false);

public sealed record SdtmXptImportProgress(
    string FileName,
    long RecordsProcessed,
    long BytesRead,
    long BytesTotal)
{
    public int Percentage => BytesTotal <= 0
        ? 0
        : (int)System.Math.Clamp(BytesRead * 100L / BytesTotal, 0, 100);
}

public sealed record SdtmXptImportResult(
    string Name,
    string? Label,
    long RecordCount,
    IReadOnlyDictionary<string, SdtmXptVariable> Variables,
    IReadOnlyList<SdtmXptValueLevelKey> ValueLevelKeys);

public sealed record SdtmXptVariable(
    string Name,
    string? Label,
    string? Format,
    int Order,
    string? DataType,
    int? SignificantDigits,
    int? Length,
    bool HasValue,
    IReadOnlyList<string> DistinctValues);

public sealed record SdtmXptWhereClauseComparison(
    string VariableName,
    string Comparator,
    IReadOnlyList<string> Values);

public sealed record SdtmXptValueLevelDimensionRequest(
    string Key,
    string VariableName,
    IReadOnlyList<IReadOnlyList<SdtmXptWhereClauseComparison>> OrGroups);

public sealed record SdtmXptValueLevelDimension(
    string? DataType,
    int? Length,
    int? SignificantDigits);

public sealed record SdtmXptValueLevelKey(
    string VariableName,
    string WhereClause,
    string Label,
    string? SelectorValue = null,
    string? DataType = null,
    int? Length = null,
    int? SignificantDigits = null,
    string? Format = null,
    string? VocabularyReference = null);

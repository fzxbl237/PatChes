using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PatChes.Models;

namespace PatChes.Services.Interface;

public interface ISdtmXptImportService
{
    Task<SdtmXptImportResult?> ImportAsync(
        ProjectFile file,
        SdtmXptImportOptions options,
        IProgress<SdtmXptImportProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> ReadDistinctValuesAsync(
        ProjectFile file,
        string variableName,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, string?>> ReadDistinctValuesWithDecodedValuesAsync(
        ProjectFile file,
        string variableName,
        string decodedValueVariableName,
        CancellationToken cancellationToken = default);

    Task<SdtmXptDataResult?> ReadDataAsync(
        ProjectFile file,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, SdtmXptValueLevelDimension>?> ReadValueLevelDimensionsAsync(
        ProjectFile file,
        IReadOnlyList<SdtmXptValueLevelDimensionRequest> requests,
        CancellationToken cancellationToken = default);
}

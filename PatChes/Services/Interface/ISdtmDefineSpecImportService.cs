using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PatChes.Models;

namespace PatChes.Services.Interface;

public readonly record struct SdtmDefineSpecImportProgress(int Percentage, string Text);

public interface ISdtmDefineSpecImportService
{
    bool IsImporting { get; }
    bool IsClearingProject { get; }

    IDisposable? TryBeginProjectClear();

    Task<int> ImportAsync(
        int projectId,
        IReadOnlyList<ProjectFile> files,
        bool requireNewDomain = false,
        IProgress<SdtmDefineSpecImportProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

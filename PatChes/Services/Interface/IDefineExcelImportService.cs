using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PatChes.Models;

namespace PatChes.Services.Interface;

public interface IDefineExcelImportService
{
    Task<bool> HasDefineDataAsync(CancellationToken cancellationToken = default);

    Task<DefineExcelImportResult> ImportAsync(Stream inputStream, CancellationToken cancellationToken = default);
}

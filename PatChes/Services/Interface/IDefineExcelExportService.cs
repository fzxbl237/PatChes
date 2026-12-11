using System.IO;
using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Enums;

namespace PatChes.Services.Interface;

public interface IDefineExcelExportService
{
    Task ExportAsync(Stream outputStream);
    Task ExportAsync(Stream outputStream, Project project, CdiscDataType dataType);
}

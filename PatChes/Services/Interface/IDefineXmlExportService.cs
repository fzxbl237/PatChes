using System.IO;
using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Enums;

namespace PatChes.Services.Interface;

public interface IDefineXmlExportService
{
    Task ExportAsync(Stream outputStream);
    Task ExportAsync(Stream outputStream, Project project, CdiscDataType dataType);
    Task<string> GenerateXmlAsync();
    Task<string> GenerateXmlAsync(Project project, CdiscDataType dataType);
}

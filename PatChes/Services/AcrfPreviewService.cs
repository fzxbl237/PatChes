using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LiteDB;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services.Interface;

namespace PatChes.Services;

public sealed class AcrfPreviewService(ICurrentProjectService projects, ILiteDatabase database)
{
    internal Task<DocumentResult> LoadCurrentAsync(CancellationToken token) =>
        LoadAsync(projects.CurrentProject?.Id ?? 0, token);

    internal Task<DocumentResult> LoadAsync(int projectId, CancellationToken token) => projectId > 0
        ? Task.Run(() => Load(projectId, token), token)
        : Task.FromResult(new DocumentResult(null, UiTextKey.AcrfPreviewNoProject));

    private DocumentResult Load(int projectId, CancellationToken token)
    {
        var file = database.GetCollection<ProjectFile>("project_files").Query()
            .Where(file => file.ProjectId == projectId && file.FileType == ProjectFileType.Acrf)
            .OrderByDescending(file => file.UploadedAt)
            .FirstOrDefault();
        if (file == null) return new DocumentResult(null, UiTextKey.AcrfPreviewNoFile);

        token.ThrowIfCancellationRequested();
        var storageId = file.StorageId.ToString();
        if (database.FileStorage.FindById(storageId) == null)
            return new DocumentResult(null, UiTextKey.AcrfPreviewMissingFile);

        using var input = database.FileStorage.OpenRead(storageId);
        using var bytes = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            bytes.Write(buffer, 0, count);
        }
        return new DocumentResult(bytes.ToArray(), null);
    }

    internal sealed record DocumentResult(byte[]? Bytes, UiTextKey? Error);
}

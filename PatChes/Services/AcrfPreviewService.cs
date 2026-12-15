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
        var bytes = LiteDbFileStorage.TryReadAllBytes(database, storageId, token);
        return bytes is null
            ? new DocumentResult(null, UiTextKey.AcrfPreviewMissingFile)
            : new DocumentResult(bytes, null);
    }

    internal sealed record DocumentResult(byte[]? Bytes, UiTextKey? Error);
}

using PatChes.Models.Enums;

namespace PatChes.Models;

public sealed record PendingProjectFileUpload(
    ProjectFileType FileType,
    string FileName,
    string LocalPath);

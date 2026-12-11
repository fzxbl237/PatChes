using PatChes.Models.Enums;

namespace PatChes.Messages;

public sealed record NavigateToFilesMessage(ProjectFileType? FileType = null);

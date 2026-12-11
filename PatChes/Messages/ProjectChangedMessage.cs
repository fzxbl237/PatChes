using CommunityToolkit.Mvvm.Messaging.Messages;

namespace PatChes.Messages;

public sealed class ProjectChangedMessage(int? selectedProjectId = null) : AsyncRequestMessage<bool>
{
    public int? SelectedProjectId { get; } = selectedProjectId;
}

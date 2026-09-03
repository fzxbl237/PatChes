namespace PatChes.Messages;

public enum DefineDataChangeReason
{
    CurrentProjectChanged,
    DataRebuilt,
    LookupRefreshed
}

public sealed record DefineDataChangedMessage(DefineDataChangeReason Reason);

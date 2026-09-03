using System;
using System.Threading;
using PatChes.Diagnostics;
using PatChes.Messages;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services.Interface;
using CommunityToolkit.Mvvm.Messaging;

namespace PatChes.Services;

public class CurrentProjectService : ICurrentProjectService
{
    private Project? _currentProject;
    private CdiscDataType _cdiscDataType;

    public event Action? Changed;

    public Project? CurrentProject
    {
        get => _currentProject;
        set
        {
            ProjectSwitchDiagnostics.Write("CurrentProjectService.set.start", $"old={ProjectSwitchDiagnostics.Describe(_currentProject)},new={ProjectSwitchDiagnostics.Describe(value)}");
            if (ReferenceEquals(_currentProject, value))
            {
                ProjectSwitchDiagnostics.Write("CurrentProjectService.set.ignored", "same object reference");
                return;
            }

            _currentProject = value;
            ProjectSwitchDiagnostics.Write("CurrentProjectService.set.changed", $"value={ProjectSwitchDiagnostics.Describe(_currentProject)}");
            WeakReferenceMessenger.Default.Send(new DefineDataChangedMessage(DefineDataChangeReason.CurrentProjectChanged));
            ProjectSwitchDiagnostics.Write("CurrentProjectService.changedMessage.sent", "reason=CurrentProjectChanged");
            Changed?.Invoke();
            ProjectSwitchDiagnostics.Write("CurrentProjectService.changedEvent.completed", "Changed invoked");
        }
    }

    public CdiscDataType CdiscDataType
    {
        get => _cdiscDataType;
        set
        {
            if (_cdiscDataType == value)
                return;

            _cdiscDataType = value;
            WeakReferenceMessenger.Default.Send(new DefineDataChangedMessage(DefineDataChangeReason.CurrentProjectChanged));
            Changed?.Invoke();
        }
    }
}

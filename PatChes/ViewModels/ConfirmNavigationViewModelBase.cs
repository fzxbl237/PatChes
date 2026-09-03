using System;
using System.Threading;
using System.Threading.Tasks;
using AsyncNavigation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using PatChes.Diagnostics;
using PatChes.Extensions;
using PatChes.Messages;
using PatChes.Services;

namespace PatChes.ViewModels;

public partial class ConfirmNavigationViewModelBase : ViewModelBase, INavigationGuard
{
    private readonly object _activeRefreshGate = new();
    private CancellationTokenSource? _activeRefreshCancellation;
    private Func<Task>? _activeProjectRefresh;
    private long _defineDataChangeVersion;

    protected ConfirmNavigationViewModelBase()
    {
        WeakReferenceMessenger.Default.Register<DefineDataChangedMessage>(this, static (recipient, message) =>
            ((ConfirmNavigationViewModelBase)recipient).ReceiveDefineDataChanged(message));
    }

    protected long DefineDataChangeVersion => Interlocked.Read(ref _defineDataChangeVersion);

    protected bool IsDefineDataVersionCurrent(long version) => DefineDataChangeVersion == version;

    private void ReceiveDefineDataChanged(DefineDataChangedMessage message)
    {
        ProjectSwitchDiagnostics.Write(
            "DefineDataChanged.received",
            $"reason={message.Reason},isLoading={IsLoading},version={DefineDataChangeVersion}");

        if (message.Reason == DefineDataChangeReason.LookupRefreshed)
        {
            ProjectSwitchDiagnostics.Write("ActiveProjectRefresh.schedule.requested", "source=LookupRefreshed");
            ScheduleActiveProjectRefresh();
            return;
        }

        if (message.Reason == DefineDataChangeReason.CurrentProjectChanged)
        {
            lock (_activeRefreshGate)
            {
                var cancellation = _activeRefreshCancellation;
                ProjectSwitchDiagnostics.Write(
                    "ActiveProjectRefresh.cancel.requested",
                    $"hasRefreshToken={cancellation != null},isCancellationRequested={cancellation?.IsCancellationRequested.ToString() ?? "<null>"},isLoading={IsLoading}");
                cancellation?.Cancel();
                _activeRefreshCancellation = null;
            }
        }

        var version = Interlocked.Increment(ref _defineDataChangeVersion);
        ProjectSwitchDiagnostics.Write("DefineDataChanged.dispatch", $"reason={message.Reason},version={version}");
        OnDefineDataChanged(message);
    }

    public IDisposable RegisterActiveProjectRefresh(Func<Task> refresh)
    {
        lock (_activeRefreshGate)
        {
            _activeProjectRefresh = refresh;
        }

        ProjectSwitchDiagnostics.Write("ActiveProjectRefresh.registered", $"viewModel={GetType().Name}");
        return new ActiveRefreshRegistration(this, refresh);
    }

    private void ScheduleActiveProjectRefresh()
    {
        CancellationTokenSource cancellation;
        lock (_activeRefreshGate)
        {
            if (_activeProjectRefresh == null)
            {
                ProjectSwitchDiagnostics.Write("ActiveProjectRefresh.schedule.skipped", "reason=no-registration");
                return;
            }

            var previousCancellation = _activeRefreshCancellation;
            previousCancellation?.Cancel();
            cancellation = new CancellationTokenSource();
            _activeRefreshCancellation = cancellation;
            ProjectSwitchDiagnostics.Write(
                "ActiveProjectRefresh.schedule.created",
                $"viewModel={GetType().Name},cancelledPrevious={previousCancellation != null}");
        }

        Dispatcher.UIThread.Post(() =>
        {
            ProjectSwitchDiagnostics.Write("ActiveProjectRefresh.dispatch", $"viewModel={GetType().Name}");
            RunActiveProjectRefreshAsync(cancellation).AwaitWithOpt(
                () => ProjectSwitchDiagnostics.Write("ActiveProjectRefresh.completed", $"viewModel={GetType().Name}"),
                exception => ProjectSwitchDiagnostics.Write("ActiveProjectRefresh.failed", $"viewModel={GetType().Name},{exception.GetType().Name}: {exception.Message}"));
        });
    }

    private async Task RunActiveProjectRefreshAsync(CancellationTokenSource cancellation)
    {
        ProjectSwitchDiagnostics.Write("ActiveProjectRefresh.run.start", $"viewModel={GetType().Name}");
        try
        {
            var waitingLogged = false;
            while (IsLoading)
            {
                if (!waitingLogged)
                {
                    ProjectSwitchDiagnostics.Write("ActiveProjectRefresh.waiting", $"viewModel={GetType().Name},reason=is-loading");
                    waitingLogged = true;
                }

                await Task.Delay(25, cancellation.Token);
            }

            Func<Task>? refresh;
            lock (_activeRefreshGate)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                refresh = _activeProjectRefresh;
            }

            if (refresh != null)
            {
                ProjectSwitchDiagnostics.Write("ActiveProjectRefresh.action.start", $"viewModel={GetType().Name}");
                await refresh();
                ProjectSwitchDiagnostics.Write("ActiveProjectRefresh.action.end", $"viewModel={GetType().Name}");
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            ProjectSwitchDiagnostics.Write("ActiveProjectRefresh.cancelled", $"viewModel={GetType().Name}");
        }
        finally
        {
            lock (_activeRefreshGate)
            {
                if (ReferenceEquals(_activeRefreshCancellation, cancellation))
                    _activeRefreshCancellation = null;
            }

            cancellation.Dispose();
            ProjectSwitchDiagnostics.Write("ActiveProjectRefresh.run.end", $"viewModel={GetType().Name}");
        }
    }

    private void UnregisterActiveProjectRefresh(Func<Task> refresh)
    {
        lock (_activeRefreshGate)
        {
            if (!ReferenceEquals(_activeProjectRefresh, refresh))
                return;

            _activeProjectRefresh = null;
            _activeRefreshCancellation?.Cancel();
            _activeRefreshCancellation = null;
        }
    }

    [ObservableProperty]
    private bool _isLoading;

    public async Task ExecuteLoadingAsync(Func<Task> action)
    {
        if (IsLoading)
        {
            ProjectSwitchDiagnostics.Write("ExecuteLoading.skipped", $"viewModel={GetType().Name},reason=is-loading");
            return;
        }

        ProjectSwitchDiagnostics.Write("ExecuteLoading.start", $"viewModel={GetType().Name}");
        try
        {
            IsLoading = true;
            await action();
            ProjectSwitchDiagnostics.Write("ExecuteLoading.completed", $"viewModel={GetType().Name}");
        }
        finally
        {
            IsLoading = false;
            ProjectSwitchDiagnostics.Write("ExecuteLoading.end", $"viewModel={GetType().Name}");
        }
    }

    public override Task OnNavigatedToAsync(NavigationContext navigationContext)
    {
        return Task.CompletedTask;
    }

    public override Task<bool> IsNavigationTargetAsync(NavigationContext navigationContext)
    {
        return Task.FromResult(true);
    }

    public override Task OnNavigatedFromAsync(NavigationContext navigationContext)
    {
        return Task.CompletedTask;
    }

    protected virtual void OnDefineDataChanged(DefineDataChangedMessage message)
    {
    }

    protected async Task<bool> ConfirmUnsavedChangesAsync(
        IDialogHostService dialogHostService,
        bool hasChanges,
        Func<Task>? saveAsync = null,
        Func<Task>? discardAsync = null)
    {
        if (!hasChanges)
            return true;

        var result = await dialogHostService.ShowDialogAsync("UnsavedChangesDialog", new DialogParameters
        {
            { "Title", "You have unsaved changes" },
            { "Message", "Do you want to save changes before leaving?" }
        });

        switch (result.Result)
        {
            case DialogButtonResult.OK:
                if (saveAsync != null)
                    await saveAsync();
                return true;
            case DialogButtonResult.No:
                if (discardAsync != null)
                    await discardAsync();
                return true;
            default:
                return false;
        }
    }

    protected async void ContinueNavigationAfterUnsavedChanges(
        NavigationContext navigationContext,
        Action<bool> continuationCallback,
        IDialogHostService dialogHostService,
        bool hasChanges,
        Func<Task>? saveAsync = null,
        Func<Task>? discardAsync = null)
    {
        var canNavigate = false;
        try
        {
            canNavigate = await ConfirmUnsavedChangesAsync(dialogHostService, hasChanges, saveAsync, discardAsync);
        }
        catch
        {
            canNavigate = false;
        }

        continuationCallback(canNavigate);
    }

    public virtual void ConfirmNavigationRequest(NavigationContext navigationContext, Action<bool> continuationCallback)
    {
        continuationCallback(true);
    }

    public Task<bool> CanNavigateAsync(NavigationContext context, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ConfirmNavigationRequest(context, completion.SetResult);
        return completion.Task;
    }

    private sealed class ActiveRefreshRegistration(
        ConfirmNavigationViewModelBase owner,
        Func<Task> refresh) : IDisposable
    {
        private ConfirmNavigationViewModelBase? _owner = owner;

        public void Dispose()
        {
            Interlocked.Exchange(ref _owner, null)?.UnregisterActiveProjectRefresh(refresh);
        }
    }
}
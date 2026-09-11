using System;
using System.Threading;
using System.Threading.Tasks;
using AsyncNavigation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using PatChes.Extensions;
using PatChes.Messages;
using PatChes.Services;

namespace PatChes.ViewModels;

public partial class ConfirmNavigationViewModelBase : ViewModelBase, INavigationGuard
{
    private readonly object _activeRefreshGate = new();
    private CancellationTokenSource? _activeRefreshCancellation;
    private Func<CancellationToken, Task>? _activeProjectRefresh;
    private long _defineDataChangeVersion;

    protected ConfirmNavigationViewModelBase()
    {
        WeakReferenceMessenger.Default.Register<DefineDataChangedMessage>(this, static (recipient, message) =>
            ((ConfirmNavigationViewModelBase)recipient).ReceiveDefineDataChanged(message));
    }

    protected long DefineDataChangeVersion => Interlocked.Read(ref _defineDataChangeVersion);

    protected bool IsDefineDataVersionCurrent(long version) => DefineDataChangeVersion == version;

    protected bool IsPageActive { get; private set; }

    private void ReceiveDefineDataChanged(DefineDataChangedMessage message)
    {
        if (message.Reason == DefineDataChangeReason.LookupRefreshed)
        {
            if (IsPageActive)
                ScheduleActiveProjectRefresh();
            return;
        }

        if (message.Reason == DefineDataChangeReason.CurrentProjectChanged)
        {
            lock (_activeRefreshGate)
            {
                var cancellation = _activeRefreshCancellation;
                cancellation?.Cancel();
                _activeRefreshCancellation = null;
            }
        }

        var version = Interlocked.Increment(ref _defineDataChangeVersion);
        OnDefineDataChanged(message);
    }

    public IDisposable RegisterActiveProjectRefresh(Func<CancellationToken, Task> refresh)
    {
        lock (_activeRefreshGate)
        {
            _activeProjectRefresh = refresh;
        }

        return new ActiveRefreshRegistration(this, refresh);
    }

    private void ScheduleActiveProjectRefresh()
    {
        CancellationTokenSource cancellation;
        lock (_activeRefreshGate)
        {
            if (_activeProjectRefresh == null)
            {
                return;
            }

            var previousCancellation = _activeRefreshCancellation;
            previousCancellation?.Cancel();
            cancellation = new CancellationTokenSource();
            _activeRefreshCancellation = cancellation;
        }

        Dispatcher.UIThread.Post(() =>
        {
            RunActiveProjectRefreshAsync(cancellation).AwaitWithOpt();
        });
    }

    private async Task RunActiveProjectRefreshAsync(CancellationTokenSource cancellation)
    {
        try
        {
            var waitingLogged = false;
            while (IsLoading)
            {
                if (!waitingLogged)
                {
                    waitingLogged = true;
                }

                await Task.Delay(25, cancellation.Token);
            }

            Func<CancellationToken, Task>? refresh;
            lock (_activeRefreshGate)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                refresh = _activeProjectRefresh;
            }

            if (refresh != null)
            {
                await refresh(cancellation.Token);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            lock (_activeRefreshGate)
            {
                if (ReferenceEquals(_activeRefreshCancellation, cancellation))
                    _activeRefreshCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private void UnregisterActiveProjectRefresh(Func<CancellationToken, Task> refresh)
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

    protected void ScheduleLoading(Func<Task> action)
    {
        Dispatcher.UIThread.Post(() => ExecuteLoadingAsync(action).AwaitWithOpt());
    }

    public async Task ExecuteLoadingAsync(Func<Task> action)
    {
        if (IsLoading)
        {
            return;
        }

        try
        {
            IsLoading = true;
            await action();
        }
        finally
        {
            IsLoading = false;
        }
    }

    public override Task OnNavigatedToAsync(NavigationContext navigationContext)
    {
        IsPageActive = true;
        return Task.CompletedTask;
    }

    public override Task<bool> IsNavigationTargetAsync(NavigationContext navigationContext)
    {
        return Task.FromResult(true);
    }

    public override Task OnNavigatedFromAsync(NavigationContext navigationContext)
    {
        IsPageActive = false;
        return Task.CompletedTask;
    }

    protected bool ProjectDataLoadCompleted { get; set; }

    protected virtual void OnDefineDataChanged(DefineDataChangedMessage message)
    {
        ProjectDataLoadCompleted = false;
    }

    protected Task RefreshProjectDataAsync(Func<CancellationToken, Task> loadAsync, CancellationToken cancellationToken)
    {
        if (ProjectDataLoadCompleted)
            return Task.CompletedTask;

        return ExecuteLoadingAsync(async () =>
        {
            var version = DefineDataChangeVersion;
            await loadAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (IsDefineDataVersionCurrent(version))
                ProjectDataLoadCompleted = true;
        });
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
        Func<CancellationToken, Task> refresh) : IDisposable
    {
        private ConfirmNavigationViewModelBase? _owner = owner;

        public void Dispose()
        {
            Interlocked.Exchange(ref _owner, null)?.UnregisterActiveProjectRefresh(refresh);
        }
    }
}
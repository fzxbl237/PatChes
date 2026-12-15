using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AsyncNavigation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using DynamicData;
using PatChes.Extensions;
using PatChes.Messages;
using PatChes.Models.Dto;
using PatChes.Services;

namespace PatChes.ViewModels;

public partial class ConfirmNavigationViewModelBase : ViewModelBase, INavigationGuard
{
    private readonly object _activeRefreshGate = new();
    private CancellationTokenSource? _activeRefreshCancellation;
    private Func<CancellationToken, Task>? _activeProjectRefresh;
    private readonly Dictionary<(object Target, string Key), CancellationTokenSource> _propertyValidations = new();

    protected ConfirmNavigationViewModelBase()
    {
        WeakReferenceMessenger.Default.Register<DefineDataChangedMessage>(this, static (recipient, message) =>
            ((ConfirmNavigationViewModelBase)recipient).ReceiveDefineDataChanged(message));
    }

    /// <summary>
    /// 本页面是否是 define 区域当前显示的页面，由 OnNavigatedToAsync / OnNavigatedFromAsync 维护。
    /// 只用来控制"要不要显示 loading"这类纯 UI 行为，不参与"要不要刷新数据"的判断：
    /// 停在 FileView 时切换 Project，页面照样在后台刷新，回到 Define 就是新数据。
    /// </summary>
    protected bool IsPageActive { get; private set; }

    private void ReceiveDefineDataChanged(DefineDataChangedMessage message)
    {

        if (message.Reason is DefineDataChangeReason.LookupRefreshed or DefineDataChangeReason.DataRebuilt)
        {
            // 这两者都表示"数据源已经就绪，可以加载了"，也是刷新的触发点：LookupRefreshed 保证
            // 校验器拿到的是新项目的 lookup 表，DataRebuilt（导入 define 之后）让页面重新读库。
            // 不看 IsPageActive —— 停在 FileView 时切换 Project 或导入也要在后台查库，
            // 回到 Define 就是新数据。
            ScheduleActiveProjectRefresh();
        }
        else if (message.Reason == DefineDataChangeReason.CurrentProjectChanged)
        {
            // 只把在途的那次刷新作废（它查的是旧项目），真正的刷新由紧随其后的 LookupRefreshed 触发。
            lock (_activeRefreshGate)
            {
                var cancellation = _activeRefreshCancellation;
                cancellation?.Cancel();
                _activeRefreshCancellation = null;
            }
        }

        RunOnUiThread(message);
    }

    private void RunOnUiThread(DefineDataChangedMessage message)
    {
        // LookupRefreshed 是从后台线程发出来的，而 OnDefineDataChanged 会改绑定属性，
        // 所以统一回到 UI 线程执行。
        if (Dispatcher.UIThread.CheckAccess())
        {
            OnDefineDataChanged(message);
            return;
        }

        Dispatcher.UIThread.Post(() => OnDefineDataChanged(message));
    }

    public IDisposable RegisterActiveProjectRefresh(Func<CancellationToken, Task> refresh)
    {
        lock (_activeRefreshGate)
        {
            _activeProjectRefresh = refresh;
        }

        // 每次进入页面都刷新，避免页面缓存与数据库数据脱节。
        if (IsPageActive)
            ScheduleActiveProjectRefresh();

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

        var dispatcher = Dispatcher.UIThread;
        // Post from a clean execution context so concurrent page refreshes don't inherit
        // the same AsyncLocal SQLite connection from the import or project-change notification.
        ThreadPool.UnsafeQueueUserWorkItem(source =>
        {
            dispatcher.Post(() => RunActiveProjectRefreshAsync(source).AwaitWithOpt(onError: exception =>
                Console.Error.WriteLine($"Failed to refresh {GetType().Name}: {exception}")));
        }, cancellation, preferLocal: false);
    }

    private async Task RunActiveProjectRefreshAsync(CancellationTokenSource cancellation)
    {
        try
        {
            while (IsLoading || IsSaving)
            {
                await Task.Delay(25, cancellation.Token);
            }

            cancellation.Token.ThrowIfCancellationRequested();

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

    [ObservableProperty]
    private bool _isSaving;

    protected readonly record struct DirtySnapshot<TDto>(
        TDto Dto,
        int DirtyVersion,
        int ValidationDirtyVersion,
        int OriginalId)
        where TDto : BaseDto;

    protected async Task ExecuteSaveAsync(Func<Task> saveAction)
    {
        if (IsSaving)
            return;

        IsSaving = true;
        try
        {
            await saveAction();
        }
        finally
        {
            IsSaving = false;
        }
    }

    protected static List<DirtySnapshot<TDto>> CaptureDirtySnapshots<TDto>(IEnumerable<TDto> items)
        where TDto : BaseDto
    {
        var snapshots = new List<DirtySnapshot<TDto>>();
        foreach (var item in items)
        {
            if (item.HasChanged || (item.HasValidationDirty && item.Id > 0))
            {
                snapshots.Add(new DirtySnapshot<TDto>(
                    item,
                    item.DirtyVersion,
                    item.ValidationDirtyVersion,
                    item.Id));
            }
        }

        return snapshots;
    }

    protected static bool CommitSavedSnapshots<TDto>(
        IReadOnlyList<DirtySnapshot<TDto>> snapshots,
        IEnumerable<TDto> allItems,
        SourceCache<TDto, int>? idKeyedCache = null)
        where TDto : BaseDto
    {
        if (idKeyedCache != null)
        {
            List<DirtySnapshot<TDto>>? rekeyed = null;
            foreach (var snapshot in snapshots)
            {
                if (snapshot.OriginalId != snapshot.Dto.Id)
                    (rekeyed ??= []).Add(snapshot);
            }

            if (rekeyed != null)
            {
                idKeyedCache.Edit(cache =>
                {
                    foreach (var snapshot in rekeyed)
                    {
                        cache.RemoveKey(snapshot.OriginalId);
                        cache.AddOrUpdate(snapshot.Dto);
                    }
                });
            }
        }

        foreach (var snapshot in snapshots)
        {
            if (snapshot.Dto.DirtyVersion == snapshot.DirtyVersion)
                snapshot.Dto.HasChanged = false;
            if (snapshot.Dto.ValidationDirtyVersion == snapshot.ValidationDirtyVersion)
                snapshot.Dto.HasValidationDirty = false;
        }

        return allItems.Any(static dto => dto.HasChanged);
    }

    protected static void MarkValidationDirtySiblings<TDto>(IEnumerable<TDto> affected, TDto? exclude = null)
        where TDto : BaseDto
    {
        foreach (var item in affected)
        {
            if (ReferenceEquals(item, exclude) || item.Id <= 0)
                continue;
            item.HasValidationDirty = true;
        }
    }

    protected static async Task PersistUnaffectedValidationSiblingsAsync<TDto>(
        IEnumerable<TDto> affectedSiblings,
        Func<List<TDto>, Task> saveAsync,
        TDto? exclude = null)
        where TDto : BaseDto
    {
        List<TDto>? toPersist = null;
        HashSet<TDto>? seen = null;
        foreach (var sibling in affectedSiblings)
        {
            if (ReferenceEquals(sibling, exclude) || sibling.Id <= 0)
                continue;

            seen ??= new HashSet<TDto>(ReferenceEqualityComparer.Instance);
            if (!seen.Add(sibling))
                continue;

            if (sibling.HasChanged)
            {
                sibling.HasValidationDirty = true;
            }
            else
            {
                (toPersist ??= []).Add(sibling);
            }
        }

        if (toPersist is null || toPersist.Count == 0)
            return;

        var snapshots = toPersist
            .Select(static dto => (Dto: dto, ValidationVersion: dto.ValidationDirtyVersion))
            .ToList();
        await saveAsync(toPersist);
        foreach (var (dto, version) in snapshots)
        {
            if (dto.ValidationDirtyVersion == version)
                dto.HasValidationDirty = false;
        }
    }

    /// <summary>
    /// Runs property validation on the UI thread with per-(target, key) cancellation so rapid
    /// sequential edits never interleave out of order or mutate UI collections from a ThreadPool worker.
    /// </summary>
    protected void SchedulePropertyValidation(object target, string key, Func<CancellationToken, Task> validationAction)
    {
        var slotKey = (target, key);
        if (_propertyValidations.TryGetValue(slotKey, out var previous))
            previous.Cancel();

        var cts = new CancellationTokenSource();
        _propertyValidations[slotKey] = cts;
        RunPropertyValidationAsync(slotKey, cts, validationAction).AwaitWithOpt(onError: exception =>
            Console.Error.WriteLine($"Failed to validate {GetType().Name}.{key}: {exception}"));
    }

    protected void CancelPendingPropertyValidations()
    {
        if (_propertyValidations.Count == 0)
            return;

        foreach (var cts in _propertyValidations.Values)
            cts.Cancel();
        _propertyValidations.Clear();
    }

    private async Task RunPropertyValidationAsync(
        (object Target, string Key) slotKey,
        CancellationTokenSource cts,
        Func<CancellationToken, Task> validationAction)
    {
        try
        {
            await validationAction(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        finally
        {
            if (_propertyValidations.TryGetValue(slotKey, out var current) && ReferenceEquals(current, cts))
                _propertyValidations.Remove(slotKey);
            cts.Dispose();
        }
    }

    protected void ScheduleLoading(Func<Task> action)
    {
        Dispatcher.UIThread.Post(() => ExecuteLoadingAsync(action).AwaitWithOpt());
    }

    public async Task ExecuteLoadingAsync(Func<Task> action)
    {
        if (IsLoading)
        {
            // 当前加载结束后重新读取，避免丢掉重叠触发的刷新。
            ScheduleActiveProjectRefresh();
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
        CancelPendingPropertyValidations();
        return Task.CompletedTask;
    }

    protected virtual void OnDefineDataChanged(DefineDataChangedMessage message)
    {
    }

    protected Task RefreshProjectDataAsync(Func<CancellationToken, Task> loadAsync, CancellationToken cancellationToken)
    {
        return ExecuteLoadingAsync(async () =>
        {
            await loadAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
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
            { "Title", UiText.Get(UiTextKey.UnsavedChangesTitle) },
            { "Message", UiText.Get(UiTextKey.UnsavedChangesMessage) }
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

using System;
using System.Collections.Frozen;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Messaging;
using PatChes.Extensions;
using PatChes.Messages;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services.Interface;
using DynamicData;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;

namespace PatChes.Services;

public sealed class LookupStore : ILookupStore
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly object _refreshScheduleGate = new();
    private CancellationTokenSource? _scheduledRefreshCancellation;
    private TimeSpan _scheduledRefreshDelay = RefreshDebounceDelay;
    private bool _refreshPosted;
    private (int? ProjectId, CdiscDataType DataType)? _loadedContext;
    private static readonly TimeSpan RefreshDebounceDelay = TimeSpan.FromMilliseconds(400);

    private readonly SourceCache<Comment, int> _comments = new(o => o.Id);
    private readonly SourceCache<Method, int> _methods = new(o => o.Id);
    private readonly SourceCache<CodeList, int> _codeLists = new(o => o.Id);
    private readonly SourceCache<Dictionary, int> _dictionaries = new(o => o.Id);
    private readonly SourceCache<Dataset, int> _datasets = new(o => o.Id);
    private readonly SourceCache<Document, int> _documents = new(o => o.Id);

    public FrozenDictionary<string, Comment> CommentsByUniqueId { get; private set; } =
        Enumerable.Empty<Comment>().ToFrozenDictionary(o => o.UniqueId ?? string.Empty, o => o);
    public FrozenDictionary<string, Method> MethodsByUniqueId { get; private set; } =
        Enumerable.Empty<Method>().ToFrozenDictionary(o => o.UniqueId ?? string.Empty, o => o);
    public FrozenDictionary<string, CodeList> CodeListsByUniqueId { get; private set; } =
        Enumerable.Empty<CodeList>().ToFrozenDictionary(o => o.UniqueId ?? string.Empty, o => o);
    public FrozenDictionary<string, Dictionary> DictionariesByUniqueId { get; private set; } =
        Enumerable.Empty<Dictionary>().ToFrozenDictionary(o => o.UniqueId ?? string.Empty, o => o);
    public FrozenDictionary<string, Document> DocumentsByUniqueId { get; private set; } =
        Enumerable.Empty<Document>().ToFrozenDictionary(o => o.UniqueId ?? string.Empty, o => o);

    public IObservable<IChangeSet<Comment, int>> Comments => _comments.Connect();
    public IObservable<IChangeSet<Method, int>> Methods => _methods.Connect();
    public IObservable<IChangeSet<CodeList, int>> CodeLists => _codeLists.Connect();
    public IObservable<IChangeSet<Dictionary, int>> Dictionaries => _dictionaries.Connect();
    public IObservable<IChangeSet<Dataset, int>> Datasets => _datasets.Connect();
    public IObservable<IChangeSet<Document, int>> Documents => _documents.Connect();

    public void UpsertMethod(Method method)
    {
        MethodsByUniqueId = _methods.Items
            .Where(o => o.Id != method.Id)
            .Append(method)
            .Where(o => !string.IsNullOrWhiteSpace(o.UniqueId))
            .ToFrozenDictionary(o => o.UniqueId ?? string.Empty, o => o);
        _methods.AddOrUpdate(method);
    }

    public void RemoveMethod(int methodId)
    {
        MethodsByUniqueId = _methods.Items
            .Where(o => o.Id != methodId && !string.IsNullOrWhiteSpace(o.UniqueId))
            .ToFrozenDictionary(o => o.UniqueId ?? string.Empty, o => o);
        _methods.RemoveKey(methodId);
    }

    public LookupStore(
        IServiceProvider serviceProvider,
        ICurrentProjectService currentProjectService)
    {
        _serviceProvider = serviceProvider;
        _currentProjectService = currentProjectService;

        currentProjectService.Changed += HandleCurrentProjectChanged;
    }

    private void HandleCurrentProjectChanged() => ScheduleRefreshAll(RefreshDebounceDelay);

    public void EnsureLoadedForCurrentProject()
    {
        var currentContext = GetCurrentContext();
        if (currentContext.ProjectId is null)
            return;

        lock (_refreshScheduleGate)
        {
            if (_loadedContext == currentContext || _refreshPosted)
                return;
        }

        ScheduleRefreshAll(TimeSpan.Zero);
    }

    private (int? ProjectId, CdiscDataType DataType) GetCurrentContext() =>
        (_currentProjectService.CurrentProject?.Id, _currentProjectService.CdiscDataType);

    private void ScheduleRefreshAll(TimeSpan delay)
    {
        lock (_refreshScheduleGate)
        {
            var previousCancellation = _scheduledRefreshCancellation;
            previousCancellation?.Cancel();
            _scheduledRefreshCancellation = new CancellationTokenSource();
            _scheduledRefreshDelay = delay;

            if (_refreshPosted)
            {
                return;
            }

            _refreshPosted = true;
        }

        // Project-change refresh reads committed data in the background. Do not inherit the
        // caller's AsyncLocal SqlSugar client: SQLite readers on that connection can close each other.
        Task refresh;
        if (ExecutionContext.IsFlowSuppressed())
        {
            refresh = Task.Run(RunScheduledRefreshAsync);
        }
        else
        {
            using (ExecutionContext.SuppressFlow())
                refresh = Task.Run(RunScheduledRefreshAsync);
        }
        refresh.AwaitWithOpt(onError: exception =>
            Console.Error.WriteLine($"Failed to refresh Define lookups: {exception}"));
    }

    private async Task RunScheduledRefreshAsync()
    {
        while (true)
        {
            CancellationTokenSource refreshCancellation;
            TimeSpan delay;
            lock (_refreshScheduleGate)
            {
                refreshCancellation = _scheduledRefreshCancellation
                    ?? throw new InvalidOperationException("A scheduled refresh token is missing.");
                delay = _scheduledRefreshDelay;
            }

            var refreshCompleted = false;
            var refreshSucceeded = false;
            try
            {
                // 连续快速切换 Project 时，只在最后一次切换停止后执行刷新。
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, refreshCancellation.Token);
                await RefreshAllAsync(refreshCancellation.Token);
                refreshSucceeded = true;
            }
            catch (OperationCanceledException) when (refreshCancellation.IsCancellationRequested)
            {
            }
            finally
            {
                lock (_refreshScheduleGate)
                {
                    if (ReferenceEquals(_scheduledRefreshCancellation, refreshCancellation))
                    {
                        _scheduledRefreshCancellation = null;
                        _refreshPosted = false;
                        refreshCompleted = true;
                    }
                }

                refreshCancellation.Dispose();
            }

            if (refreshCompleted)
            {
                if (refreshSucceeded)
                {
                    WeakReferenceMessenger.Default.Send(
                        new DefineDataChangedMessage(DefineDataChangeReason.LookupRefreshed));
                }
                return;
            }
        }
    }

    public async Task RefreshAsync(LookupKind kind)
    {
        await _refreshGate.WaitAsync();
        try
        {
            await RefreshCoreAsync(kind, CancellationToken.None);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public Task RefreshAllAsync() => RefreshAllAsync(CancellationToken.None);

    private async Task RefreshAllAsync(CancellationToken cancellationToken)
    {
        var gateAcquired = false;
        await _refreshGate.WaitAsync(cancellationToken);
        gateAcquired = true;
        try
        {
            var context = GetCurrentContext();
            if (CanRunParallelQueries())
            {
                await Task.WhenAll(
                    RunIsolatedRefreshAsync(LookupKind.Comment, cancellationToken),
                    RunIsolatedRefreshAsync(LookupKind.Method, cancellationToken),
                    RunIsolatedRefreshAsync(LookupKind.CodeList, cancellationToken),
                    RunIsolatedRefreshAsync(LookupKind.Dictionary, cancellationToken),
                    RunIsolatedRefreshAsync(LookupKind.Dataset, cancellationToken),
                    RunIsolatedRefreshAsync(LookupKind.Document, cancellationToken));
            }
            else
            {
                await RefreshCoreAsync(LookupKind.Comment, cancellationToken);
                await RefreshCoreAsync(LookupKind.Method, cancellationToken);
                await RefreshCoreAsync(LookupKind.CodeList, cancellationToken);
                await RefreshCoreAsync(LookupKind.Dictionary, cancellationToken);
                await RefreshCoreAsync(LookupKind.Dataset, cancellationToken);
                await RefreshCoreAsync(LookupKind.Document, cancellationToken);
            }
            lock (_refreshScheduleGate)
            {
                _loadedContext = context;
            }
        }
        finally
        {
            if (gateAcquired)
                _refreshGate.Release();
        }
    }

    private bool CanRunParallelQueries()
    {
        if (_serviceProvider.GetService<ISqlSugarClient>() is not AotSqlSugarScope aotScope)
            return false;

        var connectionString = aotScope.AsTenant().GetConnection("project")?.CurrentConnectionConfig?.ConnectionString;
        return !string.IsNullOrWhiteSpace(connectionString) &&
               !connectionString.Contains(":memory:", StringComparison.OrdinalIgnoreCase);
    }

    private Task RunIsolatedRefreshAsync(LookupKind kind, CancellationToken cancellationToken)
    {
        // Each concurrent lookup task needs its own AsyncLocal SqlSugarClient so pooled
        // SQLite WAL readers do not share or close each other's active reader.
        if (ExecutionContext.IsFlowSuppressed())
            return Task.Run(() => RefreshCoreAsync(kind, cancellationToken), cancellationToken);

        using (ExecutionContext.SuppressFlow())
            return Task.Run(() => RefreshCoreAsync(kind, cancellationToken), cancellationToken);
    }

    private async Task RefreshCoreAsync(LookupKind kind, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (kind)
        {
            case LookupKind.Comment:
            {
                var items = await _serviceProvider.GetRequiredService<ICommentService>().GetAllCommentsAsync();
                cancellationToken.ThrowIfCancellationRequested();
                CommentsByUniqueId = items
                    .Where(o => !o.HasErrors && !string.IsNullOrWhiteSpace(o.UniqueId))
                    .ToFrozenDictionary(o => o.UniqueId ?? string.Empty, o => o);
                _comments.Edit(cache =>
                {
                    cache.Clear();
                    cache.AddOrUpdate(items);
                });
                break;
            }
            case LookupKind.Method:
            {
                var items = await _serviceProvider.GetRequiredService<IMethodService>().GetAllMethodsWithoutErrorAsync();
                cancellationToken.ThrowIfCancellationRequested();
                MethodsByUniqueId = items
                    .Where(o => !string.IsNullOrWhiteSpace(o.UniqueId))
                    .ToFrozenDictionary(o => o.UniqueId ?? string.Empty, o => o);
                _methods.Edit(cache =>
                {
                    cache.Clear();
                    cache.AddOrUpdate(items);
                });
                break;
            }
            case LookupKind.CodeList:
            {
                var items = await _serviceProvider.GetRequiredService<ICodeListService>().GetAllCodeListsWithoutErrorAsync();
                cancellationToken.ThrowIfCancellationRequested();
                CodeListsByUniqueId = items
                    .Where(o => !string.IsNullOrWhiteSpace(o.UniqueId))
                    .GroupBy(o => o.UniqueId!, StringComparer.Ordinal)
                    .ToFrozenDictionary(
                        group => group.Key,
                        group => group.OrderByDescending(o => o.Id).First(),
                        StringComparer.Ordinal);
                _codeLists.Edit(cache =>
                {
                    cache.Clear();
                    cache.AddOrUpdate(items);
                });
                break;
            }
            case LookupKind.Dictionary:
            {
                var items = await _serviceProvider.GetRequiredService<IDictionaryService>().GetAllDictionariesWithoutErrorAsync();
                cancellationToken.ThrowIfCancellationRequested();
                DictionariesByUniqueId = items
                    .Where(o => !string.IsNullOrWhiteSpace(o.UniqueId))
                    .ToFrozenDictionary(o => o.UniqueId ?? string.Empty, o => o);
                _dictionaries.Edit(cache =>
                {
                    cache.Clear();
                    cache.AddOrUpdate(items);
                });
                break;
            }
            case LookupKind.Dataset:
            {
                var items = await _serviceProvider.GetRequiredService<IDatasetService>().GetAllDatasetsWithoutErrorAsync();
                cancellationToken.ThrowIfCancellationRequested();
                _datasets.Edit(cache =>
                {
                    cache.Clear();
                    cache.AddOrUpdate(items);
                });
                break;
            }
            case LookupKind.Document:
            {
                var items = await _serviceProvider.GetRequiredService<IDocumentService>().GetAllDocumentsWithoutErrorAsync();
                cancellationToken.ThrowIfCancellationRequested();
                DocumentsByUniqueId = items
                    .Where(o => !string.IsNullOrWhiteSpace(o.UniqueId))
                    .ToFrozenDictionary(o => o.UniqueId ?? string.Empty, o => o);
                _documents.Edit(cache =>
                {
                    cache.Clear();
                    cache.AddOrUpdate(items);
                });
                break;
            }
        }
    }
}

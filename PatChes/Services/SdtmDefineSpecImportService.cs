using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Messaging;
using LiteDB;
using PatChes.Extensions;
using PatChes.Messages;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Models.Settings;
using PatChes.Services.Interface;
using SqlSugar;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Annotations;

namespace PatChes.Services;

public sealed class SdtmDefineSpecImportService : ISdtmDefineSpecImportService
{
    private readonly ILiteDatabase _liteDatabase;
    private readonly ISqlSugarClient _sqlSugar;
    private readonly IVariableService _variableService;
    private readonly ICodeListService _codeListService;
    private readonly IMessageService _messageService;
    private readonly INotificationService _notificationService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly IDatasetService _datasetService;
    private readonly IMethodService _methodService;
    private readonly ILookupStore _lookupStore;
    private readonly ISdtmXptImportService _sdtmXptImportService;
    private readonly ILiteCollection<ProjectFile> _files;

    private readonly Dictionary<string, Variable?> _standardVariableCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, VariableCodeList?> _variableCodeListCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CodeListReference?> _codeListReferenceCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<CodeListTerm>> _codeListTermsCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, CodeListTerm>> _codeListTermIndexCache = new(StringComparer.OrdinalIgnoreCase);
    private SdtmImportStandardSnapshot? _sdtmImportStandardSnapshot;
    // Import and clear share one atomic state so neither can start while the other owns it.
    private const int Idle = 0;
    private const int Importing = 1;
    private const int ClearingProject = 2;
    private int _operation;

    private sealed class ProjectClearLease(SdtmDefineSpecImportService owner) : IDisposable
    {
        private SdtmDefineSpecImportService? _owner = owner;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _owner, null) is { } service)
                Volatile.Write(ref service._operation, Idle);
        }
    }

    private sealed class SdtmImportStandardSnapshot
    {
        public Dictionary<string, Dataset> Datasets { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Variable> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, VariableCodeList?> VariableCodeLists { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, CodeListReference?> CodeListReferences { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<CodeListTerm>> CodeListTerms { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Dictionary<string, CodeListTerm>> CodeListTermIndex { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public SdtmDefineSpecImportService(
        ILiteDatabase liteDatabase,
        ISqlSugarClient sqlSugar,
        IVariableService variableService,
        ICodeListService codeListService,
        IMessageService messageService,
        INotificationService notificationService,
        ICurrentProjectService currentProjectService,
        IDatasetService datasetService,
        IMethodService methodService,
        ILookupStore lookupStore,
        ISdtmXptImportService sdtmXptImportService)
    {
        _liteDatabase = liteDatabase;
        _sqlSugar = sqlSugar;
        _variableService = variableService;
        _codeListService = codeListService;
        _messageService = messageService;
        _notificationService = notificationService;
        _currentProjectService = currentProjectService;
        _datasetService = datasetService;
        _methodService = methodService;
        _lookupStore = lookupStore;
        _sdtmXptImportService = sdtmXptImportService;
        _files = _liteDatabase.GetCollection<ProjectFile>("project_files");
    }

    public bool IsImporting => Volatile.Read(ref _operation) == Importing;
    public bool IsClearingProject => Volatile.Read(ref _operation) == ClearingProject;

    public IDisposable? TryBeginProjectClear() =>
        Interlocked.CompareExchange(ref _operation, ClearingProject, Idle) == Idle
            ? new ProjectClearLease(this)
            : null;

    public async Task<int> ImportAsync(
        int projectId,
        IReadOnlyList<ProjectFile> files,
        bool requireNewDomain = false,
        IProgress<SdtmDefineSpecImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (files.Count == 0)
        {
            RunOnUiThread(() => _messageService.Info("当前项目没有可导入的 SDTM XPT 文件。"));
            return 0;
        }

        var operation = Interlocked.CompareExchange(ref _operation, Importing, Idle);
        if (operation != Idle)
        {
            if (operation == ClearingProject)
                RunOnUiThread(() => _notificationService.Warning(UiText.Get(UiTextKey.ProjectClearInProgress)));
            return 0;
        }

        try
        {
            // Run all SQLite queries, snapshot loading, PDF annotation parsing, regex matching,
            // and database writes on a background thread so the UI thread stays responsive under AOT.
            return await Task.Run(
                () => ImportCoreAsync(projectId, files, requireNewDomain, progress, cancellationToken),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            progress?.Report(new SdtmDefineSpecImportProgress(0, "SDTM import cancelled"));
            RunOnUiThread(() => _messageService.Info("SDTM import was cancelled."));
            return 0;
        }
        finally
        {
            ClearSdtmImportCaches();
            Volatile.Write(ref _operation, Idle);
        }
    }

    private async Task<int> ImportCoreAsync(
        int projectId,
        IReadOnlyList<ProjectFile> files,
        bool requireNewDomain,
        IProgress<SdtmDefineSpecImportProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var importDb = _sqlSugar.CreateIsolatedClient();
        var projectDb = importDb.GetConnection("project");
        var settingDb = importDb.GetConnection("setting");
        var transactionActive = false;
        try
        {
            if (requireNewDomain && await WarnIfSdtmDomainExistsAsync(
                    projectId, Path.GetFileNameWithoutExtension(files[0].FileName).ToUpperInvariant(), projectDb))
                return 0;

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new SdtmDefineSpecImportProgress(0, "Preparing SDTM import"));
            ClearSdtmImportCaches();
            var (datasets, codeLists, parsedFiles) = await BuildSdtmImportAsync(
                projectId,
                files,
                settingDb,
                progress,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (datasets.Count == 0)
            {
                progress?.Report(new SdtmDefineSpecImportProgress(0, "未读取到可导入的 SDTM 数据"));
                RunOnUiThread(() => _messageService.Warning("无法读取所选 SDTM XPT 文件，未导入任何数据。"));
                return 0;
            }

            progress?.Report(new SdtmDefineSpecImportProgress(96, "Building code lists…"));
            var (finalCodeLists, codeListDictionary) = await BuildFinalCodeListsAsync(codeLists, projectId);
            cancellationToken.ThrowIfCancellationRequested();
            LinkCodeListsToVariables(datasets, finalCodeLists, codeListDictionary);

            progress?.Report(new SdtmDefineSpecImportProgress(96, "Loading aCRF annotations…"));
            var acrfAnnotations = LoadAcrfFreeTextAnnotations(projectId, cancellationToken);
            ApplyVariablePages(datasets, acrfAnnotations);

            cancellationToken.ThrowIfCancellationRequested();
            EnsureCurrentSdtmProject(projectId);

            progress?.Report(new SdtmDefineSpecImportProgress(97, "Saving datasets and variables…"));
            await projectDb.Ado.BeginTranAsync();
            transactionActive = true;
            if (requireNewDomain && await WarnIfSdtmDomainExistsAsync(projectId, datasets[0].Name!, projectDb))
            {
                await projectDb.Ado.RollbackTranAsync();
                transactionActive = false;
                return 0;
            }

            if (requireNewDomain)
                await ReuseExistingSdtmCodeListsAsync(datasets, projectId, projectDb);

            await _datasetService.InsertDatasetsAsync(datasets, projectDb);
            cancellationToken.ThrowIfCancellationRequested();
            EnsureCurrentSdtmProject(projectId);

            progress?.Report(new SdtmDefineSpecImportProgress(98, "Initializing template methods…"));
            await _methodService.InitializeTemplateMethodsAsync(
                datasets.SelectMany(dataset => dataset.Variables ?? []).ToList(),
                importDb);
            cancellationToken.ThrowIfCancellationRequested();
            EnsureCurrentSdtmProject(projectId);

            progress?.Report(new SdtmDefineSpecImportProgress(98, "Building value levels…"));
            var valueLevels = await BuildSdtmValueLevelsAsync(parsedFiles, projectId, projectDb, cancellationToken);
            ApplyValueLevelPages(valueLevels, acrfAnnotations);
            cancellationToken.ThrowIfCancellationRequested();
            if (valueLevels.Count > 0)
            {
                progress?.Report(new SdtmDefineSpecImportProgress(99, $"Saving {valueLevels.Count} value levels…"));
                await projectDb.Utilities.PageEachAsync(valueLevels, 500, async page =>
                {
                    await projectDb.Insertable(page).ExecuteCommandAsync();
                });
            }

            cancellationToken.ThrowIfCancellationRequested();
            EnsureCurrentSdtmProject(projectId);
            progress?.Report(new SdtmDefineSpecImportProgress(99, "Committing transaction…"));
            await projectDb.Ado.CommitTranAsync();
            transactionActive = false;
            progress?.Report(new SdtmDefineSpecImportProgress(99, "Refreshing lookups…"));
            await _lookupStore.RefreshAllAsync();

            WeakReferenceMessenger.Default.Send(
                new DefineDataChangedMessage(DefineDataChangeReason.DataRebuilt));
            progress?.Report(new SdtmDefineSpecImportProgress(100, "SDTM import completed"));
            var datasetCount = datasets.Count;
            var valueLevelCount = valueLevels.Count;
            RunOnUiThread(() => _notificationService.Success(
                $"Loaded {datasetCount} dataset(s) and {valueLevelCount} value level(s) from SDTM XPT files"));
            return datasetCount;
        }
        catch (OperationCanceledException)
        {
            await RollbackSdtmImportAsync(projectDb, transactionActive);
            progress?.Report(new SdtmDefineSpecImportProgress(0, "SDTM import cancelled"));
            RunOnUiThread(() => _messageService.Info("SDTM import was cancelled."));
            return 0;
        }
        catch
        {
            await RollbackSdtmImportAsync(projectDb, transactionActive);
            throw;
        }
    }

    private static void RunOnUiThread(Action action)
    {
        if (Application.Current == null || Dispatcher.UIThread.CheckAccess())
        {
            action();
            return;
        }

        Dispatcher.UIThread.Post(action);
    }

    private sealed class ForwardingProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private async Task<(List<Dataset> Datasets, List<CodeList> CodeLists, List<SdtmXptImportResult> ParsedFiles)> BuildSdtmImportAsync(
        int projectId,
        IReadOnlyList<ProjectFile> files,
        ISqlSugarClient settingDb,
        IProgress<SdtmDefineSpecImportProgress>? progress,
        CancellationToken cancellationToken)
    {
        List<Dataset> datasets = [];
        List<CodeList> codeLists = [];
        List<SdtmXptImportResult> parsedFiles = [];

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IProgress<SdtmXptImportProgress>? xptProgress = progress == null
                ? null
                : new ForwardingProgress<SdtmXptImportProgress>(value =>
                    progress.Report(new SdtmDefineSpecImportProgress(
                        value.Percentage,
                        $"{value.FileName}: {value.RecordsProcessed:N0} records ({value.Percentage}%)")));
            var parsedFile = await _sdtmXptImportService.ImportAsync(
                file,
                new SdtmXptImportOptions(IncludeCodeListVariables: true, CollectValueLevelKeys: true),
                xptProgress,
                cancellationToken);
            if (parsedFile != null)
                parsedFiles.Add(parsedFile);
        }

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new SdtmDefineSpecImportProgress(95, "Building SDTM metadata…"));
        _sdtmImportStandardSnapshot = await LoadSdtmImportStandardSnapshotAsync(settingDb, cancellationToken);
        foreach (var parsedFile in parsedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dataset = await BuildDatasetAsync(parsedFile, projectId, codeLists);
            datasets.Add(dataset);
        }

        return (datasets, codeLists, parsedFiles);
    }

    private async Task<SdtmImportStandardSnapshot> LoadSdtmImportStandardSnapshotAsync(
        ISqlSugarClient settingDb,
        CancellationToken cancellationToken)
    {
        // Bypass SqlSugar's reflection-heavy AOT entity binder on large setting tables
        // (16k+ template_variable rows & 47k+ code_list_term rows), reducing load time from >10s to <100ms.
        var snapshot = new SdtmImportStandardSnapshot();
        var sdtmType = (int)CdiscDataType.Sdtm;

        cancellationToken.ThrowIfCancellationRequested();
        using (var reader = await settingDb.Ado.GetDataReaderAsync(
                   """
                   SELECT Name, Label, Class, SubClass, Structure, KeyVariables, Standard, HasNoData, Repeating, ReferenceData, Language
                   FROM [template_dataset]
                   WHERE CdiscDataType = @dataType AND Name IS NOT NULL
                   """,
                   new SugarParameter("@dataType", sdtmType)))
        {
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = GetNullableString(reader, 0);
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                snapshot.Datasets[name] = new Dataset
                {
                    Name = name,
                    Label = GetNullableString(reader, 1),
                    Class = GetNullableString(reader, 2),
                    SubClass = GetNullableString(reader, 3),
                    Structure = GetNullableString(reader, 4),
                    KeyVariables = GetNullableString(reader, 5),
                    Standard = GetNullableString(reader, 6),
                    HasNoData = GetNullableString(reader, 7),
                    Repeating = GetNullableString(reader, 8),
                    ReferenceData = GetNullableString(reader, 9),
                    Language = reader.IsDBNull(10) ? default : (Language)reader.GetInt32(10),
                    CdiscDataType = CdiscDataType.Sdtm
                };
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        using (var reader = await settingDb.Ado.GetDataReaderAsync(
                   """
                   SELECT DatasetName, VariableName, Mandatory, Role
                   FROM [template_variable]
                   WHERE CdiscDataType = @dataType AND DatasetName IS NOT NULL AND VariableName IS NOT NULL
                   """,
                   new SugarParameter("@dataType", sdtmType)))
        {
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var datasetName = GetNullableString(reader, 0);
                var variableName = GetNullableString(reader, 1);
                if (string.IsNullOrWhiteSpace(datasetName) || string.IsNullOrWhiteSpace(variableName))
                    continue;

                snapshot.Variables[$"{datasetName}|{variableName}"] = new Variable
                {
                    DatasetName = datasetName,
                    VariableName = variableName,
                    Mandatory = GetNullableString(reader, 2),
                    Role = GetNullableString(reader, 3),
                    CdiscDataType = CdiscDataType.Sdtm
                };
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        using (var reader = await settingDb.Ado.GetDataReaderAsync(
                   """
                   SELECT variable_name, code_list_ref, code_list_code, code_list_name
                   FROM [variable_code_list]
                   WHERE variable_name IS NOT NULL
                   """))
        {
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var variableName = GetNullableString(reader, 0);
                if (string.IsNullOrWhiteSpace(variableName))
                    continue;

                snapshot.VariableCodeLists[variableName] = new VariableCodeList
                {
                    VariableName = variableName,
                    CodeListRef = GetNullableString(reader, 1),
                    CodeListCode = GetNullableString(reader, 2),
                    CodeListName = GetNullableString(reader, 3)
                };
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        using (var reader = await settingDb.Ado.GetDataReaderAsync(
                   """
                   SELECT code_list_ref, code_list_code, code_list_name, extensible
                   FROM [code_list_reference]
                   WHERE code_list_ref IS NOT NULL
                   """))
        {
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var codeListRef = GetNullableString(reader, 0);
                if (string.IsNullOrWhiteSpace(codeListRef))
                    continue;

                snapshot.CodeListReferences[codeListRef] = new CodeListReference
                {
                    CodeListRef = codeListRef,
                    CodeListCode = GetNullableString(reader, 1),
                    CodeListName = GetNullableString(reader, 2),
                    Extensible = GetNullableString(reader, 3)
                };
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        using (var reader = await settingDb.Ado.GetDataReaderAsync(
                   """
                   SELECT id, code_list_ref, code_value, code, decoded_value
                   FROM [code_list_term]
                   WHERE code_list_ref IS NOT NULL
                   """))
        {
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var codeListRef = GetNullableString(reader, 1);
                if (string.IsNullOrWhiteSpace(codeListRef))
                    continue;

                var term = new CodeListTerm
                {
                    Id = reader.IsDBNull(0) ? 0 : reader.GetInt32(0),
                    CodeListRef = codeListRef,
                    CodeValue = GetNullableString(reader, 2),
                    Code = GetNullableString(reader, 3),
                    DecodedValue = GetNullableString(reader, 4)
                };

                if (!snapshot.CodeListTerms.TryGetValue(codeListRef, out var terms))
                {
                    terms = [];
                    snapshot.CodeListTerms[codeListRef] = terms;
                }
                terms.Add(term);

                if (!string.IsNullOrWhiteSpace(term.CodeValue))
                {
                    if (!snapshot.CodeListTermIndex.TryGetValue(codeListRef, out var index))
                    {
                        index = new Dictionary<string, CodeListTerm>(StringComparer.Ordinal);
                        snapshot.CodeListTermIndex[codeListRef] = index;
                    }
                    index.TryAdd(term.CodeValue, term);
                }
            }
        }

        foreach (var pair in snapshot.Variables)
            _standardVariableCache[pair.Key] = pair.Value;
        foreach (var pair in snapshot.VariableCodeLists)
            _variableCodeListCache[pair.Key] = pair.Value;
        foreach (var pair in snapshot.CodeListReferences)
            _codeListReferenceCache[pair.Key] = pair.Value;
        foreach (var pair in snapshot.CodeListTerms)
            _codeListTermsCache[pair.Key] = pair.Value;
        foreach (var pair in snapshot.CodeListTermIndex)
            _codeListTermIndexCache[pair.Key] = pair.Value;

        return snapshot;
    }

    private static string? GetNullableString(IDataRecord reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private void EnsureCurrentSdtmProject(int projectId)
    {
        if (_currentProjectService.CurrentProject?.Id != projectId)
            throw new OperationCanceledException("Current project changed during SDTM import.");
    }

    private async Task ReuseExistingSdtmCodeListsAsync(
        IEnumerable<Dataset> datasets,
        int projectId,
        ISqlSugarClient projectDb)
    {
        var variables = datasets.SelectMany(dataset => dataset.Variables ?? [])
            .Where(variable => !string.IsNullOrWhiteSpace(variable.CodeListUniqueId))
            .ToList();
        var uniqueIds = variables
            .Select(variable => variable.CodeListUniqueId!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (uniqueIds.Count == 0)
            return;

        var existingCodeLists = (await projectDb.Queryable<CodeList>()
                .Where(codeList => codeList.ProjectId == projectId &&
                                   codeList.CdiscDataType == CdiscDataType.Sdtm &&
                                   codeList.UniqueId != null)
                .OrderByDescending(codeList => codeList.Id)
                .ToListAsync())
            .Where(codeList => uniqueIds.Contains(codeList.UniqueId!, StringComparer.OrdinalIgnoreCase))
            .ToList();
        var existingByUniqueId = existingCodeLists
            .Where(codeList => !string.IsNullOrWhiteSpace(codeList.UniqueId))
            .GroupBy(codeList => codeList.UniqueId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var variable in variables)
        {
            if (!existingByUniqueId.TryGetValue(variable.CodeListUniqueId!, out var existingCodeList))
                continue;

            variable.CodeListId = existingCodeList.Id;
            variable.CodeListUniqueId = existingCodeList.UniqueId;
            variable.CodeList = null;
        }
    }

    private async Task<bool> WarnIfSdtmDomainExistsAsync(
        int projectId,
        string datasetName,
        ISqlSugarClient projectDb)
    {
        var exists = await projectDb.Queryable<Dataset>()
            .Where(dataset => dataset.ProjectId == projectId &&
                              dataset.CdiscDataType == CdiscDataType.Sdtm &&
                              dataset.Name != null)
            .AnyAsync(dataset => dataset.Name == datasetName);
        if (!exists)
            return false;

        RunOnUiThread(() => _messageService.Warning($"SDTM 域 {datasetName} 已存在，未执行任何操作。"));
        return true;
    }

    internal static string ResolveStandardDatasetName(string datasetName) =>
        datasetName.StartsWith("SUPP", StringComparison.OrdinalIgnoreCase)
            ? "SUPPQUAL"
            : datasetName;

    private async Task<Dataset> BuildDatasetAsync(
        SdtmXptImportResult parsedFile,
        int projectId,
        List<CodeList> codeLists)
    {
        var name = parsedFile.Name;
        var queryName = ResolveStandardDatasetName(name);
        var datasetStd = _sdtmImportStandardSnapshot?.Datasets.GetValueOrDefault(queryName);
        var dataset = new Dataset
        {
            Name = name,
            Label = parsedFile.Label,
            Class = datasetStd?.Class,
            Structure = datasetStd?.Structure,
            KeyVariables = datasetStd?.KeyVariables,
            Standard = datasetStd?.Standard,
            HasNoData = parsedFile.RecordCount > 0 ? "No" : "Yes",
            Repeating = datasetStd?.Repeating,
            ReferenceData = datasetStd?.ReferenceData,
            ProjectId = projectId,
            CdiscDataType = CdiscDataType.Sdtm
        };

        List<Variable> variables = [];
        foreach (var parsedVariable in parsedFile.Variables.Values.OrderBy(variable => variable.Order))
        {
            var variable = await BuildVariableAsync(name, parsedVariable, projectId);
            var codeList = await BuildCodeListAsync(name, parsedVariable, variable, projectId);
            if (codeList != null)
                codeLists.Add(codeList);

            variables.Add(variable);
        }

        dataset.Variables = variables;
        return dataset;
    }

    private static bool IsDateTimeDataType(string? dataType)
    {
        return dataType is not null && (dataType.Equals("datetime", StringComparison.OrdinalIgnoreCase)
               || dataType.Equals("date", StringComparison.OrdinalIgnoreCase)
               || dataType.Equals("time", StringComparison.OrdinalIgnoreCase)
               || dataType.Equals("partialDate", StringComparison.OrdinalIgnoreCase)
               || dataType.Equals("partialTime", StringComparison.OrdinalIgnoreCase)
               || dataType.Equals("partialDatetime", StringComparison.OrdinalIgnoreCase)
               || dataType.Equals("partialDateTime", StringComparison.OrdinalIgnoreCase)
               || dataType.Equals("incompleteDatetime", StringComparison.OrdinalIgnoreCase)
               || dataType.Equals("durationDatetime", StringComparison.OrdinalIgnoreCase));
    }

    private static string? NormalizeImportedFormat(string? format)
    {
        if (string.IsNullOrWhiteSpace(format))
            return null;

        var normalized = format.Trim();
        if (Regex.IsMatch(normalized, @"^(?:\$\d*|BEST(?:\d+(?:\.\d+)?)?)\.?$", RegexOptions.IgnoreCase))
            return null;

        return format;
    }

    private async Task<Variable> BuildVariableAsync(
        string datasetName,
        SdtmXptVariable parsedVariable,
        int projectId)
    {
        var variableName = parsedVariable.Name;
        var standardVariable = await GetCachedStandardVariableAsync(datasetName, variableName);
        var origin = variableName.InferOrigin();

        return new Variable
        {
            Order = parsedVariable.Order,
            DatasetName = datasetName,
            VariableName = variableName.ToUpper(),
            Label = parsedVariable.Label,
            DataType = parsedVariable.DataType,
            Length = IsDateTimeDataType(parsedVariable.DataType) ? null : parsedVariable.Length,
            SignificantDigits = parsedVariable.SignificantDigits,
            Format = IsDateTimeDataType(parsedVariable.DataType)
                ? null
                : NormalizeImportedFormat(parsedVariable.Format == "$"
                    ? "$" + parsedVariable.Length
                    : parsedVariable.Format),
            Mandatory = standardVariable?.Mandatory,
            Role = standardVariable?.Role,
            HasNoData = parsedVariable.HasValue ? "No" : "Yes",
            ProjectId = projectId,
            Origin = origin,
            Source = !string.IsNullOrWhiteSpace(origin) ? "Sponsor" : null,
            CdiscDataType = CdiscDataType.Sdtm
        };
    }

    private async Task<CodeList?> BuildCodeListAsync(
        string datasetName,
        SdtmXptVariable parsedVariable,
        Variable variable,
        int projectId)
    {
        var variableName = parsedVariable.Name;
        var codeListRef = await GetCachedCodeListRefAsync(variableName.ToUpper());
        if (codeListRef == null)
            return null;

        var codeListRefName = codeListRef.CodeListRef;
        var entries = parsedVariable.DistinctValues;
        var refName = codeListRefName?.Split(".").LastOrDefault();
        var codeListReference = await GetCachedCodeListReferenceAsync(codeListRefName);
        return new CodeList
        {
            CdiscDataType = CdiscDataType.Sdtm,
            ProjectId = projectId,
            Code = codeListRef.CodeListCode,
            Type = variable.DataType,
            Terminology = "SDTM 2025-09-26",
            UniqueId = $"{datasetName}.{variableName}.{refName}",
            CodeListRef = codeListReference?.CodeListRef,
            Name = codeListReference?.CodeListName,
            Terms = await BuildTermsAsync(codeListRefName, entries, projectId)
        };
    }

    private Task<List<Term>> BuildTermsAsync(
        string? codeListRefName,
        IEnumerable<string?>? entries,
        int projectId)
    {
        _codeListTermIndexCache.TryGetValue(codeListRefName ?? string.Empty, out var termIndex);
        List<Term> terms = [];
        var termOrder = 1;
        foreach (var dataEntry in entries ?? [])
        {
            var codeListTerm = !string.IsNullOrWhiteSpace(dataEntry) && termIndex != null
                ? termIndex.GetValueOrDefault(dataEntry)
                : null;
            terms.Add(new Term
            {
                Order = termOrder++,
                Name = dataEntry,
                Code = codeListTerm?.Code,
                DecodedValue = codeListTerm?.DecodedValue,
                CdiscDataType = CdiscDataType.Sdtm,
                ProjectId = projectId
            });
        }

        return Task.FromResult(terms);
    }

    private async Task<(List<CodeList> FinalCodeLists, Dictionary<string, string?> CodeListDictionary)>
        BuildFinalCodeListsAsync(List<CodeList> codeLists, int projectId)
    {
        Dictionary<string, string?> codeListDictionary = new();
        List<CodeList> finalCodeLists = [];
        var epochCodeLists = codeLists
            .Where(o => o.UniqueId?.EndsWith("EPOCH", StringComparison.OrdinalIgnoreCase) == true)
            .ToList();
        var codeListsForSplit = codeLists.Except(epochCodeLists).ToList();

        AddEpochCodeList(epochCodeLists, finalCodeLists, codeListDictionary);

        var singleReferenceCodeLists = codeListsForSplit
            .GroupBy(o => o.UniqueId?.Split(".").LastOrDefault())
            .Where(group => group.Count() == 1)
            .SelectMany(group => group)
            .ToList();
        AddSingleReferenceCodeLists(singleReferenceCodeLists, finalCodeLists, codeListDictionary);

        var domainCodeLists = codeListsForSplit
            .GroupBy(o => $"{o.UniqueId?.Split(".").FirstOrDefault()}.{o.UniqueId?.Split(".").LastOrDefault()}")
            .Where(group => group.Count() == 1)
            .SelectMany(group => group)
            .Where(o => !singleReferenceCodeLists.Contains(o))
            .ToList();
        await AddDomainCodeListsAsync(domainCodeLists, projectId, finalCodeLists, codeListDictionary);

        var variableCodeLists = codeListsForSplit
            .Where(o => !singleReferenceCodeLists.Contains(o) && !domainCodeLists.Contains(o))
            .ToList();
        await AddVariableCodeListsAsync(variableCodeLists, projectId, finalCodeLists, codeListDictionary);

        SetTermCodeListUniqueIds(finalCodeLists);
        return (finalCodeLists, codeListDictionary);
    }

    private static void AddEpochCodeList(
        List<CodeList> epochCodeLists,
        List<CodeList> finalCodeLists,
        Dictionary<string, string?> codeListDictionary)
    {
        if (epochCodeLists.Count == 0)
            return;

        var variableWithDatasets = epochCodeLists
            .Select(GetVariableWithDataset)
            .Where(o => !string.IsNullOrWhiteSpace(o))
            .ToList();
        var epochCodeList = epochCodeLists[0];
        epochCodeList.UniqueId = "EPOCH";
        epochCodeList.Terms = epochCodeLists
            .SelectMany(o => o.Terms ?? [])
            .DistinctBy(o => (o.Name, o.Code, o.DecodedValue))
            .Select((term, index) =>
            {
                term.Order = index + 1;
                return term;
            })
            .ToList();
        finalCodeLists.Add(epochCodeList);

        foreach (var variableWithDataset in variableWithDatasets)
            codeListDictionary[variableWithDataset!] = epochCodeList.UniqueId;
    }

    private static void AddSingleReferenceCodeLists(
        List<CodeList> codeLists,
        List<CodeList> finalCodeLists,
        Dictionary<string, string?> codeListDictionary)
    {
        foreach (var codeList in codeLists)
        {
            var variableWithDataset = GetVariableWithDataset(codeList);
            var codeListRef = codeList.UniqueId?.Split(".").LastOrDefault();
            codeList.UniqueId = codeListRef;
            finalCodeLists.Add(codeList);
            if (!string.IsNullOrWhiteSpace(variableWithDataset))
                codeListDictionary.Add(variableWithDataset, codeListRef);
        }
    }

    private async Task AddDomainCodeListsAsync(
        List<CodeList> codeLists,
        int projectId,
        List<CodeList> finalCodeLists,
        Dictionary<string, string?> codeListDictionary)
    {
        foreach (var codeList in codeLists)
        {
            var variableWithDataset = GetVariableWithDataset(codeList);
            var codeListRef = codeList.UniqueId?.Split(".").LastOrDefault();
            var dataset = codeList.UniqueId?.Split(".").FirstOrDefault();

            if (codeListRef == "Y" || codeListRef == "NY" || codeListRef == "ND")
            {
                var inferCodeListOid = codeList.Terms?.Select(o => o.Name).ToList().InferCodeListOid();
                switch (codeListRef)
                {
                    case "Y": inferCodeListOid = "CL.Y"; break;
                    case "ND": inferCodeListOid = "CL.ND"; break;
                }

                codeList.Terms = await GetStandardTermsAsync(inferCodeListOid, projectId, true);
                codeList.UniqueId = codeListRef;
                var codeListReference = await GetCachedCodeListReferenceAsync(inferCodeListOid);
                codeList.Name = codeListReference?.CodeListName;
            }
            else if (!string.IsNullOrWhiteSpace(dataset) && dataset.StartsWith("SUPP") && codeListRef == "DOMAIN")
            {
                var replace = dataset.Replace("SUPP", "");
                codeList.UniqueId = $"{codeListRef}.{replace}";
                codeList.Name = $"{codeList.Name} ({replace})";
            }
            else
            {
                codeList.UniqueId = $"{codeListRef}.{dataset}";
                codeList.Name = $"{codeList.Name} ({dataset})";
            }

            AddCodeListIfHasTerms(codeList, variableWithDataset, finalCodeLists, codeListDictionary);
        }
    }

    private async Task AddVariableCodeListsAsync(
        List<CodeList> codeLists,
        int projectId,
        List<CodeList> finalCodeLists,
        Dictionary<string, string?> codeListDictionary)
    {
        foreach (var codeList in codeLists)
        {
            var variableWithDataset = GetVariableWithDataset(codeList);
            var codeListRef = codeList.UniqueId?.Split(".").LastOrDefault();
            var dataset = codeList.UniqueId?.Split(".").FirstOrDefault();
            var variable = variableWithDataset?.Split(".").LastOrDefault();

            if (codeListRef == "Y" || codeListRef == "NY")
            {
                var inferCodeListOid = codeList.Terms?.Select(o => o.Name).ToList().InferCodeListOid();
                switch (codeListRef)
                {
                    case "Y": inferCodeListOid = "CL.Y"; break;
                    case "NY": inferCodeListOid = "CL.NY"; break;
                }

                codeList.Terms = await GetStandardTermsAsync(inferCodeListOid, projectId, false);
                codeList.UniqueId = codeListRef;
                var codeListReference = await GetCachedCodeListReferenceAsync(codeListRef);
                codeList.Name = codeListReference?.CodeListName;
            }
            else if (codeListRef == "DOMAIN")
            {
                codeList.UniqueId = $"{variable}.{dataset}";
                codeList.Name = variable == "RDOMAIN"
                    ? $"Related Domain Abbreviation ({dataset})"
                    : $"{codeList.Name} ({dataset})";
            }
            else
            {
                codeList.UniqueId = $"{codeListRef}.{variable}";
                codeList.Name = $"{codeList.Name} ({variable})";
            }

            AddCodeListIfHasTerms(codeList, variableWithDataset, finalCodeLists, codeListDictionary);
        }
    }

    private async Task<List<Term>> GetStandardTermsAsync(string? codeListOid, int projectId, bool assignOrder)
    {
        var codeListTerms = await GetCachedCodeListTermsAsync(codeListOid);
        List<Term> terms = [];
        var order = 1;
        foreach (var codeListTerm in codeListTerms)
        {
            terms.Add(new Term
            {
                Name = codeListTerm.CodeValue,
                DecodedValue = codeListTerm.DecodedValue,
                CdiscDataType = CdiscDataType.Sdtm,
                ProjectId = projectId,
                Code = codeListTerm.Code,
                Order = assignOrder ? order++ : 0
            });
        }

        return terms;
    }

    private static void AddCodeListIfHasTerms(
        CodeList codeList,
        string? variableWithDataset,
        List<CodeList> finalCodeLists,
        Dictionary<string, string?> codeListDictionary)
    {
        if (codeList.Terms?.Count <= 0)
            return;

        if (!codeListDictionary.Values.Contains(codeList.UniqueId))
            finalCodeLists.Add(codeList);

        if (!string.IsNullOrWhiteSpace(variableWithDataset))
            codeListDictionary.Add(variableWithDataset, codeList.UniqueId);
    }

    private async Task<Variable?> GetCachedStandardVariableAsync(string datasetName, string variableName)
    {
        var standardDatasetName = ResolveStandardDatasetName(datasetName);
        var key = $"{standardDatasetName}|{variableName}";
        if (_standardVariableCache.TryGetValue(key, out var cached))
            return cached;
        if (_sdtmImportStandardSnapshot != null)
        {
            cached = _sdtmImportStandardSnapshot.Variables.GetValueOrDefault(key);
            _standardVariableCache[key] = cached;
            return cached;
        }

        var standardVariable = await _variableService.GetStandardVariableByDatasetAndVariableNameAsync(
            standardDatasetName,
            variableName,
            CdiscDataType.Sdtm);
        _standardVariableCache[key] = standardVariable;
        return standardVariable;
    }

    private async Task<VariableCodeList?> GetCachedCodeListRefAsync(string variableName)
    {
        if (_variableCodeListCache.TryGetValue(variableName, out var cached))
            return cached;
        if (_sdtmImportStandardSnapshot != null)
        {
            cached = _sdtmImportStandardSnapshot.VariableCodeLists.GetValueOrDefault(variableName);
            _variableCodeListCache[variableName] = cached;
            return cached;
        }

        var codeListRef = await _codeListService.GetCodeListRefByVariableAsync(variableName);
        _variableCodeListCache[variableName] = codeListRef;
        return codeListRef;
    }

    private async Task<CodeListReference?> GetCachedCodeListReferenceAsync(string? codeListOid)
    {
        if (string.IsNullOrWhiteSpace(codeListOid))
            return null;
        if (_codeListReferenceCache.TryGetValue(codeListOid, out var cached))
            return cached;
        if (_sdtmImportStandardSnapshot != null)
        {
            cached = _sdtmImportStandardSnapshot.CodeListReferences.GetValueOrDefault(codeListOid);
            _codeListReferenceCache[codeListOid] = cached;
            return cached;
        }

        var codeListReference = await _codeListService.GetCodeListReferenceByOidAsync(codeListOid);
        _codeListReferenceCache[codeListOid] = codeListReference;
        return codeListReference;
    }

    private async Task<List<CodeListTerm>> GetCachedCodeListTermsAsync(string? codeListOid)
    {
        if (string.IsNullOrWhiteSpace(codeListOid))
            return [];
        if (_codeListTermsCache.TryGetValue(codeListOid, out var cached))
            return cached;
        if (_sdtmImportStandardSnapshot != null)
        {
            cached = _sdtmImportStandardSnapshot.CodeListTerms.GetValueOrDefault(codeListOid) ?? [];
            _codeListTermsCache[codeListOid] = cached;
            _codeListTermIndexCache[codeListOid] = _sdtmImportStandardSnapshot.CodeListTermIndex
                .GetValueOrDefault(codeListOid) ?? new Dictionary<string, CodeListTerm>(StringComparer.Ordinal);
            return cached;
        }

        var codeListTerms = await _codeListService.GetCodeListTermsAsync(codeListOid);
        _codeListTermsCache[codeListOid] = codeListTerms;
        _codeListTermIndexCache[codeListOid] = codeListTerms
            .Where(o => !string.IsNullOrWhiteSpace(o.CodeValue))
            .GroupBy(o => o.CodeValue!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        return codeListTerms;
    }

    private void ClearSdtmImportCaches()
    {
        _standardVariableCache.Clear();
        _variableCodeListCache.Clear();
        _codeListReferenceCache.Clear();
        _codeListTermsCache.Clear();
        _codeListTermIndexCache.Clear();
        _sdtmImportStandardSnapshot = null;
    }

    private List<AcrfFreeTextAnnotation> LoadAcrfFreeTextAnnotations(int projectId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var acrfFile = _files.Query()
            .Where(file => file.ProjectId == projectId && file.FileType == ProjectFileType.Acrf)
            .OrderByDescending(file => file.UploadedAt)
            .FirstOrDefault();
        if (acrfFile == null)
            return [];

        try
        {
            using var stream = LiteDbFileStorage.TryOpenRead(_liteDatabase, acrfFile.StorageId.ToString(), cancellationToken);
            if (stream is null)
                return [];

            using var document = PdfDocument.Open(stream, new ParsingOptions());
            var annotations = new List<AcrfFreeTextAnnotation>();
            foreach (var page in document.GetPages())
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var annotation in page.GetAnnotations())
                {
                    if (annotation.Type == AnnotationType.FreeText && !string.IsNullOrWhiteSpace(annotation.Content))
                        annotations.Add(new AcrfFreeTextAnnotation(page.Number, annotation.Content.Trim()));
                }
            }

            return annotations;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return [];
        }
    }

    private static void ApplyVariablePages(
        IEnumerable<Dataset> datasets,
        IReadOnlyCollection<AcrfFreeTextAnnotation> annotations)
    {
        if (annotations.Count == 0)
            return;

        var pagesByVariableName = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var variable in datasets.SelectMany(dataset => dataset.Variables ?? []))
        {
            if (string.IsNullOrWhiteSpace(variable.VariableName))
                continue;

            if (!pagesByVariableName.TryGetValue(variable.VariableName, out var pages))
            {
                var variableName = variable.VariableName;
                var regex = new Regex(
                    $"(?<![\\p{{L}}\\p{{N}}_]){Regex.Escape(variableName)}(?![\\p{{L}}\\p{{N}}_])",
                    RegexOptions.IgnoreCase);
                pages = FormatAnnotationPages(annotations.Where(annotation =>
                    annotation.Content.Contains(variableName, StringComparison.OrdinalIgnoreCase) &&
                    regex.IsMatch(annotation.Content)));
                pagesByVariableName[variableName] = pages;
            }

            variable.Pages = pages;
        }
    }

    private static void ApplyValueLevelPages(
        IEnumerable<ValueLevel> valueLevels,
        IReadOnlyCollection<AcrfFreeTextAnnotation> annotations)
    {
        if (annotations.Count == 0)
            return;

        foreach (var valueLevel in valueLevels)
        {
            var condition = GetLastValueLevelCondition(valueLevel.WhereClause);
            if (condition == null)
                continue;

            var isQnam = string.Equals(condition.Value.Field, "QNAM", StringComparison.OrdinalIgnoreCase);
            var pattern = isQnam
                ? BuildSupplementalQualifierAnnotationPattern(condition.Value.Value, valueLevel.Dataset)
                : BuildValueLevelConditionPattern(condition.Value.Field, condition.Value.Value);
            var quickToken = isQnam ? condition.Value.Value.Trim() : condition.Value.Field;
            var regex = new Regex(pattern, RegexOptions.IgnoreCase);
            valueLevel.Pages = FormatAnnotationPages(annotations.Where(annotation =>
                (string.IsNullOrEmpty(quickToken) || annotation.Content.Contains(quickToken, StringComparison.OrdinalIgnoreCase)) &&
                regex.IsMatch(annotation.Content)));
        }
    }

    private static (string Field, string Value)? GetLastValueLevelCondition(string? whereClause)
    {
        if (string.IsNullOrWhiteSpace(whereClause))
            return null;

        var lastCondition = Regex.Split(whereClause, @"\s+and\s+", RegexOptions.IgnoreCase).LastOrDefault();
        if (string.IsNullOrWhiteSpace(lastCondition))
            return null;

        var match = Regex.Match(
            lastCondition,
            @"^\s*(?<field>[A-Za-z][A-Za-z0-9_]*)\s*(?:EQ|=)\s*(?<value>.+?)\s*$",
            RegexOptions.IgnoreCase);
        return match.Success
            ? (match.Groups["field"].Value, match.Groups["value"].Value)
            : null;
    }

    private static string BuildValueLevelConditionPattern(string field, string value)
    {
        var valuePattern = string.Join(
            @"\s+",
            Regex.Split(value.Trim(), @"\s+").Select(Regex.Escape));
        return $"(?<![\\p{{L}}\\p{{N}}_]){Regex.Escape(field)}\\s*=\\s*{valuePattern}(?![\\p{{L}}\\p{{N}}_])";
    }

    private static string BuildSupplementalQualifierAnnotationPattern(string qualifier, string? dataset)
    {
        var supplementalDataset = dataset?.Trim();
        if (string.IsNullOrWhiteSpace(supplementalDataset))
            return "(?!)";
        if (!supplementalDataset.StartsWith("SUPP", StringComparison.OrdinalIgnoreCase))
            supplementalDataset = "SUPP" + supplementalDataset;

        var qualifierPattern = string.Join(
            @"\s+",
            Regex.Split(qualifier.Trim(), @"\s+").Select(Regex.Escape));
        return $"(?<![\\p{{L}}\\p{{N}}_]){qualifierPattern}\\s+in\\s+{Regex.Escape(supplementalDataset)}(?![\\p{{L}}\\p{{N}}_])";
    }

    private static string? FormatAnnotationPages(IEnumerable<AcrfFreeTextAnnotation> annotations)
    {
        var pages = annotations
            .Select(annotation => annotation.Page)
            .Distinct()
            .OrderBy(page => page)
            .ToList();
        return pages.Count == 0 ? null : string.Join(" ", pages);
    }

    private sealed record AcrfFreeTextAnnotation(int Page, string Content);

    private static string? GetVariableWithDataset(CodeList codeList)
    {
        return codeList.UniqueId?.LastIndexOf('.') switch
        {
            > 0 and var idx => codeList.UniqueId.Substring(0, idx),
            _ => codeList.UniqueId
        };
    }

    private static void SetTermCodeListUniqueIds(List<CodeList> codeLists)
    {
        foreach (var codeList in codeLists)
        {
            if (codeList.Terms == null)
                continue;

            foreach (var term in codeList.Terms)
                term.CodeListUniqueId = codeList.UniqueId;
        }
    }

    private static void LinkCodeListsToVariables(
        List<Dataset> datasets,
        List<CodeList> codeLists,
        Dictionary<string, string?> codeListDictionary)
    {
        var codeListByUniqueId = codeLists.ToDictionary(o => o.UniqueId ?? string.Empty, o => o);
        foreach (var dataset in datasets)
        {
            if (dataset.Variables == null)
                return;

            foreach (var variable in dataset.Variables)
            {
                var oid = $"{variable.DatasetName}.{variable.VariableName}";
                codeListDictionary.TryGetValue(oid, out var codeListRef);
                if (string.IsNullOrWhiteSpace(codeListRef))
                    continue;

                codeListByUniqueId.TryGetValue(codeListRef, out var codeList);
                variable.CodeList = codeList;
                variable.CodeListUniqueId = codeList?.UniqueId;
            }
        }
    }

    private async Task RollbackSdtmImportAsync(ISqlSugarClient projectDb, bool transactionActive)
    {
        if (!transactionActive)
            return;

        try
        {
            await projectDb.Ado.RollbackTranAsync();
        }
        finally
        {
            await _lookupStore.RefreshAllAsync();
        }
    }

    private async Task<List<ValueLevel>> BuildSdtmValueLevelsAsync(
        IReadOnlyCollection<SdtmXptImportResult> parsedFiles,
        int projectId,
        ISqlSugarClient projectDb,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var datasetNames = parsedFiles.Select(file => file.Name).ToList();
        if (datasetNames.Count == 0)
            return [];

        var datasets = await projectDb.Queryable<Dataset>()
            .Where(dataset => dataset.ProjectId == projectId
                              && dataset.CdiscDataType == CdiscDataType.Sdtm
                              && datasetNames.Contains(dataset.Name!))
            .OrderByDescending(dataset => dataset.Id)
            .ToListAsync();
        var datasetByName = datasets
            .Where(dataset => !string.IsNullOrWhiteSpace(dataset.Name))
            .GroupBy(dataset => dataset.Name!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var variables = await projectDb.Queryable<Variable>()
            .Where(variable => variable.ProjectId == projectId && variable.CdiscDataType == CdiscDataType.Sdtm)
            .OrderByDescending(variable => variable.Id)
            .ToListAsync();
        var variableByDatasetAndName = variables
            .Where(variable => !string.IsNullOrWhiteSpace(variable.DatasetName)
                               && !string.IsNullOrWhiteSpace(variable.VariableName))
            .GroupBy(variable => $"{variable.DatasetName}.{variable.VariableName}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var codeLists = await projectDb.Queryable<CodeList>()
            .Where(codeList => codeList.ProjectId == projectId && codeList.CdiscDataType == CdiscDataType.Sdtm)
            .OrderByDescending(codeList => codeList.Id)
            .ToListAsync();
        var codeListByUniqueId = codeLists
            .Where(codeList => !string.IsNullOrWhiteSpace(codeList.UniqueId))
            .GroupBy(codeList => codeList.UniqueId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        List<ValueLevel> valueLevels = [];
        foreach (var parsedFile in parsedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!datasetByName.TryGetValue(parsedFile.Name, out var dataset))
                continue;

            var orderByVariable = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in parsedFile.ValueLevelKeys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!variableByDatasetAndName.TryGetValue($"{parsedFile.Name}.{key.VariableName}", out var variable))
                    continue;

                codeListByUniqueId.TryGetValue(variable.CodeListUniqueId ?? string.Empty, out var codeList);
                if (parsedFile.Name.Equals("TS", StringComparison.OrdinalIgnoreCase)
                    && key.VariableName.Equals("TSVAL", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(key.VocabularyReference, "CDISC CT", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(key.SelectorValue))
                {
                    var codeListRef = await GetCachedCodeListRefAsync(
                        $"TS.TSVAL.TSPARMCD.EQ.{key.SelectorValue}");
                    if (codeListRef != null)
                    {
                        codeListByUniqueId.TryGetValue(codeListRef.CodeListRef ?? string.Empty, out codeList);
                        codeList ??= codeLists.FirstOrDefault(item => item.Code == codeListRef.CodeListCode);
                    }
                }

                var hasStreamedMetadata = !string.IsNullOrWhiteSpace(key.DataType);
                var dataType = hasStreamedMetadata ? key.DataType : variable.DataType;
                var isSupplemental = parsedFile.Name.StartsWith("SUPP", StringComparison.OrdinalIgnoreCase);
                var order = orderByVariable.GetValueOrDefault(key.VariableName) + 1;
                orderByVariable[key.VariableName] = order;
                valueLevels.Add(new ValueLevel
                {
                    Order = order,
                    Dataset = parsedFile.Name,
                    DatasetId = dataset.Id,
                    Variable = key.VariableName,
                    VariableId = variable.Id,
                    WhereClause = key.WhereClause,
                    Label = key.Label,
                    Type = dataType,
                    Length = IsDateTimeDataType(dataType)
                        ? null
                        : hasStreamedMetadata ? key.Length : variable.Length,
                    Digits = hasStreamedMetadata ? key.SignificantDigits : variable.SignificantDigits,
                    Format = IsDateTimeDataType(dataType)
                        ? null
                        : NormalizeImportedFormat(hasStreamedMetadata ? key.Format : variable.Format),
                    Mandatory = "No",
                    CodeListId = codeList?.Id ?? 0,
                    CodeListUniqueId = codeList?.UniqueId,
                    Origin = isSupplemental ? "Collected" : "Protocol",
                    Source = isSupplemental ? "Investigator" : "Sponsor",
                    ProjectId = projectId,
                    CdiscDataType = CdiscDataType.Sdtm
                });
            }
        }

        return valueLevels;
    }
}

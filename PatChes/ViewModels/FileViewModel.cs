using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CancellationToken = System.Threading.CancellationToken;
using CancellationTokenSource = System.Threading.CancellationTokenSource;
using AtomUI.Desktop.Controls;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Models.Settings;
using PatChes.Services;
using PatChes.Services.Interface;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using PatChes.Messages;
using Dm.util;
using LiteDB;
using Mapster;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using AsyncNavigation;
using SqlSugar;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Annotations;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.ViewModels;

public partial class FileViewModel : ViewModelBase
{
    private readonly ILiteDatabase _liteDatabase;
    private readonly ISqlSugarClient _sqlSugar;
    private readonly IVariableService _variableService;
    private readonly ICodeListService _codeListService;
    private readonly IMessageService _messageService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly IDialogHostService _dialogHostService;
    private readonly IDatasetService _datasetService;
    private readonly IMethodService _methodService;
    private readonly ILookupStore _lookupStore;
    private readonly ISdtmXptImportService _sdtmXptImportService;
    private readonly ILiteCollection<ProjectFile> _files;
    private CancellationTokenSource? _sdtmImportCancellationTokenSource;
    private readonly Dictionary<string, Variable?> _standardVariableCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, VariableCodeList?> _variableCodeListCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CodeListReference?> _codeListReferenceCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<CodeListTerm>> _codeListTermsCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, CodeListTerm>> _codeListTermIndexCache = new(StringComparer.OrdinalIgnoreCase);
    private SdtmImportStandardSnapshot? _sdtmImportStandardSnapshot;

    private sealed class SdtmImportStandardSnapshot
    {
        public Dictionary<string, Dataset> Datasets { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Variable> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, VariableCodeList?> VariableCodeLists { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, CodeListReference?> CodeListReferences { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<CodeListTerm>> CodeListTerms { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Dictionary<string, CodeListTerm>> CodeListTermIndex { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    [ObservableProperty]
    private Project? _currentProject;

    [ObservableProperty]
    private ProjectFileType _selectedFileType = ProjectFileType.Protocol;

    [ObservableProperty]
    private bool _isSdtmImporting;

    [ObservableProperty]
    private int _sdtmImportProgress;

    [ObservableProperty]
    private string? _sdtmImportProgressText;

    partial void OnSelectedFileTypeChanged(ProjectFileType value)
    {
        LoadFiles();
    }

    public AvaloniaList<ProjectFile> Files { get; } = [];

    public ProjectFileType[] FileTypes { get; } = Enum.GetValues<ProjectFileType>();

    public FileViewModel(
        ILiteDatabase liteDatabase,
        ISqlSugarClient sqlSugar,
        IVariableService variableService,
        ICodeListService  codeListService,
        IMessageService messageService,
        ICurrentProjectService currentProjectService,
        IDialogHostService dialogHostService,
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
        _currentProjectService = currentProjectService;
        _dialogHostService = dialogHostService;
        _datasetService = datasetService;
        _methodService = methodService;
        _lookupStore = lookupStore;
        _sdtmXptImportService = sdtmXptImportService;
        _files = _liteDatabase.GetCollection<ProjectFile>("project_files");
        _files.EnsureIndex(x => x.ProjectId);
        _files.EnsureIndex(x => x.FileType);
    }

    [RelayCommand]
    private async Task Upload()
    {
        if (CurrentProject == null || CurrentProject.Id == 0)
        {
            _messageService.Error("Please select a project before uploading files");
            return;
        }

        var topLevel = TopLevel.GetTopLevel(Window.GetMainWindow());
        if (topLevel == null)
            return;

        var storageFiles = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Project Files",
            AllowMultiple = SelectedFileType is ProjectFileType.Sdtm or ProjectFileType.Adam,
            FileTypeFilter = SelectedFileType switch
            {
                ProjectFileType.Protocol or ProjectFileType.Acrf =>
                    [new FilePickerFileType("PDF Files") { Patterns = ["*.pdf"] }],
                ProjectFileType.Sdtm or ProjectFileType.Adam =>
                    [new FilePickerFileType("XPT Files") { Patterns = ["*.xpt"] }],
                _ => []
            }
        });

        if (!storageFiles.Any())
            return;

        var existingFiles = _files.Query()
            .Where(x => x.ProjectId == CurrentProject.Id && x.FileType == SelectedFileType)
            .ToList();

        if (SelectedFileType is ProjectFileType.Protocol or ProjectFileType.Acrf && existingFiles.Any())
        {
            var replaceResult = await _dialogHostService.ShowDialogAsync(
                "ConfirmDialog",
                new DialogParameters
                {
                    { "Title", "Replace existing files" },
                    { "Message", $"{SelectedFileType} already exists in current project. Do you want to replace the existing file(s)?" }
                });

            if (replaceResult.Result != DialogButtonResult.OK)
                return;

            foreach (var existingFile in existingFiles)
            {
                _liteDatabase.FileStorage.Delete(existingFile.StorageId.ToString());
                _files.Delete(existingFile.Id);
            }
        }

        foreach (var storageFile in storageFiles)
        {
            await using var stream = await storageFile.OpenReadAsync();
            var storageId = ObjectId.NewObjectId();
            _liteDatabase.FileStorage.Upload(storageId.ToString(), storageFile.Name, stream);
            var projectFile = new ProjectFile
            {
                ProjectId = CurrentProject.Id,
                FileType = SelectedFileType,
                FileName = storageFile.Name,
                Size = stream.Length,
                UploadedAt = DateTime.Now,
                StorageId = storageId
            };

            _files.Insert(projectFile);
        }

        LoadFiles();
        _messageService.Success($"{storageFiles.Count} file(s) uploaded successfully");
    }

    [RelayCommand]
    private void Delete(ProjectFile? file)
    {
        if (file == null)
            return;

        _liteDatabase.FileStorage.Delete(file.StorageId.ToString());
        _files.Delete(file.Id);
        Files.Remove(file);
    }

    [RelayCommand]
    private void CancelSdtmImport()
    {
        _sdtmImportCancellationTokenSource?.Cancel();
    }

    [RelayCommand]
    private async Task LoadStandardSdtmDatasets()
    {
        if (CurrentProject == null || CurrentProject.Id == 0)
        {
            _messageService.Error("Please select a project first");
            return;
        }

        if (SelectedFileType != ProjectFileType.Sdtm)
        {
            _messageService.Error("Please switch to SDTM file type first");
            return;
        }

        _sdtmImportCancellationTokenSource?.Dispose();
        _sdtmImportCancellationTokenSource = new CancellationTokenSource();
        var cancellationTokenSource = _sdtmImportCancellationTokenSource;
        var cancellationToken = cancellationTokenSource.Token;
        var transactionActive = false;
        IsSdtmImporting = true;
        SdtmImportProgress = 0;
        SdtmImportProgressText = "Preparing SDTM import";
        try
        {
            ClearSdtmImportCaches();
            var (datasets, codeLists, parsedFiles) = await BuildSdtmImportAsync(
                CurrentProject.Id,
                Files.ToList(),
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            var (finalCodeLists, codeListDictionary) = await BuildFinalCodeListsAsync(codeLists, CurrentProject.Id);
            cancellationToken.ThrowIfCancellationRequested();
            LinkCodeListsToVariables(datasets, finalCodeLists, codeListDictionary);

            var acrfAnnotations = LoadAcrfFreeTextAnnotations(CurrentProject.Id);
            ApplyVariablePages(datasets, acrfAnnotations);

            await _sqlSugar.Ado.BeginTranAsync();
            transactionActive = true;
            await _datasetService.InsertDatasetsAsync(datasets);
            cancellationToken.ThrowIfCancellationRequested();
            await _methodService.InitializeTemplateMethodsAsync(
                datasets.SelectMany(dataset => dataset.Variables ?? []).ToList());
            cancellationToken.ThrowIfCancellationRequested();

            var valueLevels = await BuildSdtmValueLevelsAsync(parsedFiles, CurrentProject.Id, cancellationToken);
            ApplyValueLevelPages(valueLevels, acrfAnnotations);
            cancellationToken.ThrowIfCancellationRequested();
            if (valueLevels.Count > 0)
                await _sqlSugar.Insertable(valueLevels).ExecuteCommandAsync();

            cancellationToken.ThrowIfCancellationRequested();
            await _sqlSugar.Ado.CommitTranAsync();
            transactionActive = false;
            await _lookupStore.RefreshAllAsync();

            WeakReferenceMessenger.Default.Send(
                new DefineDataChangedMessage(DefineDataChangeReason.DataRebuilt));
            SdtmImportProgress = 100;
            SdtmImportProgressText = "SDTM import completed";
            _messageService.Success($"Loaded {datasets.Count} dataset(s) and {valueLevels.Count} value level(s) from SDTM XPT files");
        }
        catch (OperationCanceledException)
        {
            await RollbackSdtmImportAsync(transactionActive);
            SdtmImportProgressText = "SDTM import cancelled";
            _messageService.Info("SDTM import was cancelled.");
        }
        catch
        {
            await RollbackSdtmImportAsync(transactionActive);
            throw;
        }
        finally
        {
            IsSdtmImporting = false;
            cancellationTokenSource.Dispose();
            _sdtmImportCancellationTokenSource = null;
        }
    }

    private async Task<(List<Dataset> Datasets, List<CodeList> CodeLists, List<SdtmXptImportResult> ParsedFiles)> BuildSdtmImportAsync(
        int projectId,
        List<ProjectFile> files,
        CancellationToken cancellationToken)
    {
        List<Dataset> datasets = [];
        List<CodeList> codeLists = [];
        List<SdtmXptImportResult> parsedFiles = [];

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var progress = new Progress<SdtmXptImportProgress>(value =>
            {
                SdtmImportProgress = value.Percentage;
                SdtmImportProgressText = $"{value.FileName}: {value.RecordsProcessed:N0} records ({value.Percentage}%)";
            });
            var parsedFile = await _sdtmXptImportService.ImportAsync(
                file,
                new SdtmXptImportOptions(IncludeCodeListVariables: true, CollectValueLevelKeys: true),
                progress,
                cancellationToken);
            if (parsedFile != null)
                parsedFiles.Add(parsedFile);
        }

        cancellationToken.ThrowIfCancellationRequested();
        _sdtmImportStandardSnapshot = await LoadSdtmImportStandardSnapshotAsync(cancellationToken);
        foreach (var parsedFile in parsedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dataset = await BuildDatasetAsync(parsedFile, projectId, codeLists);
            datasets.Add(dataset);
        }

        return (datasets, codeLists, parsedFiles);
    }

    private async Task<SdtmImportStandardSnapshot> LoadSdtmImportStandardSnapshotAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var datasetTemplates = await _sqlSugar.AsTenant()
            .QueryableWithAttr<DatasetTemplate>()
            .ToListAsync();

        cancellationToken.ThrowIfCancellationRequested();
        var variableTemplates = await _sqlSugar.AsTenant()
            .QueryableWithAttr<VariableTemplate>()
            .Where(template => template.CdiscDataType == CdiscDataType.Sdtm)
            .Select<Variable>()
            .ToListAsync();

        cancellationToken.ThrowIfCancellationRequested();
        var variableCodeLists = await _sqlSugar.AsTenant()
            .QueryableWithAttr<VariableCodeList>()
            .ToListAsync();

        cancellationToken.ThrowIfCancellationRequested();
        var codeListReferences = await _sqlSugar.AsTenant()
            .QueryableWithAttr<CodeListReference>()
            .ToListAsync();

        cancellationToken.ThrowIfCancellationRequested();
        var codeListTerms = await _sqlSugar.AsTenant()
            .QueryableWithAttr<CodeListTerm>()
            .ToListAsync();

        var snapshot = new SdtmImportStandardSnapshot();
        foreach (var template in datasetTemplates.Where(template =>
                     template.CdiscDataType == CdiscDataType.Sdtm &&
                     !string.IsNullOrWhiteSpace(template.Name)))
        {
            snapshot.Datasets[template.Name!] = template.Adapt<Dataset>();
        }

        foreach (var variable in variableTemplates.Where(variable =>
                     !string.IsNullOrWhiteSpace(variable.DatasetName) &&
                     !string.IsNullOrWhiteSpace(variable.VariableName)))
        {
            snapshot.Variables[$"{variable.DatasetName}|{variable.VariableName}"] = variable;
        }

        foreach (var variableCodeList in variableCodeLists.Where(variableCodeList =>
                     !string.IsNullOrWhiteSpace(variableCodeList.VariableName)))
        {
            snapshot.VariableCodeLists[variableCodeList.VariableName!] = variableCodeList;
        }

        foreach (var reference in codeListReferences.Where(reference =>
                     !string.IsNullOrWhiteSpace(reference.CodeListRef)))
        {
            snapshot.CodeListReferences[reference.CodeListRef!] = reference;
        }

        foreach (var group in codeListTerms
                     .Where(term => !string.IsNullOrWhiteSpace(term.CodeListRef))
                     .GroupBy(term => term.CodeListRef!, StringComparer.OrdinalIgnoreCase))
        {
            var terms = group.ToList();
            snapshot.CodeListTerms[group.Key] = terms;
            snapshot.CodeListTermIndex[group.Key] = terms
                .Where(term => !string.IsNullOrWhiteSpace(term.CodeValue))
                .GroupBy(term => term.CodeValue!, StringComparer.Ordinal)
                .ToDictionary(grouped => grouped.Key, grouped => grouped.First(), StringComparer.Ordinal);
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

    private async Task<Dataset> BuildDatasetAsync(
        SdtmXptImportResult parsedFile,
        int projectId,
        List<CodeList> codeLists)
    {
        var name = parsedFile.Name;
        string queryName = name.StartsWith("SUPP") ? "SUPPQUAL" : name;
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
        {
            return null;
        }

        var codeListRefName = codeListRef.CodeListRef;
        var entries = parsedVariable.DistinctValues;
        var refName = codeListRefName?.Split(".").LastOrDefault();
        var codeListReference = await GetCachedCodeListReferenceAsync(codeListRefName);
        var codeList = new CodeList
        {
            CdiscDataType = CdiscDataType.Sdtm,
            ProjectId = projectId,
            Code = codeListRef.CodeListCode,
            Type = variable.DataType,
            // todo: need dynamic Terminology;
            Terminology = "SDTM 2025-09-26",
            UniqueId = $"{datasetName}.{variableName}.{refName}",
            CodeListRef = codeListReference?.CodeListRef,
            Name = codeListReference?.CodeListName,
            Terms = await BuildTermsAsync(codeListRefName, entries, projectId)
        };

        // if (codeListRefName == "CL.NY")
        // {
        //     codeList.UniqueId = entries.InferCodeListOid().Split(".").LastOrDefault();
        //     var codeListReference = await _codeListService.GetCodeListReferenceByOidAsync(codeList.UniqueId);
        //     codeList.Name = codeListReference?.CodeListName;
        //     var codeListTerms = await _codeListService.GetCodeListTermsAsync(entries.InferCodeListOid());
        // }else if (codeListRefName == "CL.DOMAIN")
        // {
        //     codeList.UniqueId = $"DOMAIN.{datasetName}";
        //     codeList.Name = $"Domain Abbreviation ({datasetName})";
        // }
        // if (await _codeListService.VariableHasCodeListAsync(variableName))
        // {
        //     var terms = dataEntries.Where(o=>o.HasValue).Select(o=>o.ToString()).Distinct();
        //     
        // }

        return codeList;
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
        var key = $"{datasetName}|{variableName}";
        if (_standardVariableCache.TryGetValue(key, out var cached))
            return cached;
        if (_sdtmImportStandardSnapshot != null)
        {
            cached = _sdtmImportStandardSnapshot.Variables.GetValueOrDefault(key);
            _standardVariableCache[key] = cached;
            return cached;
        }

        var standardVariable = await _variableService.GetStandardVariableByDatasetAndVariableNameAsync(
            datasetName,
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

    private async Task<CodeListTerm?> GetCachedCodeListTermAsync(string? codeListOid, string? codeValue)
    {
        if (string.IsNullOrWhiteSpace(codeListOid) || string.IsNullOrWhiteSpace(codeValue))
            return null;

        await GetCachedCodeListTermsAsync(codeListOid);
        return _codeListTermIndexCache[codeListOid].GetValueOrDefault(codeValue);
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

    private List<AcrfFreeTextAnnotation> LoadAcrfFreeTextAnnotations(int projectId)
    {
        var acrfFile = _files.Query()
            .Where(file => file.ProjectId == projectId && file.FileType == ProjectFileType.Acrf)
            .OrderByDescending(file => file.UploadedAt)
            .FirstOrDefault();
        if (acrfFile == null)
            return [];

        var storedFile = _liteDatabase.FileStorage.FindById(acrfFile.StorageId.ToString());
        if (storedFile == null)
            return [];

        try
        {
            using var stream = new MemoryStream();
            storedFile.CopyTo(stream);
            stream.Position = 0;
            using var document = PdfDocument.Open(stream, new ParsingOptions());

            return document.GetPages()
                .SelectMany(page => page.GetAnnotations()
                    .Where(annotation => annotation.Type == AnnotationType.FreeText
                                         && !string.IsNullOrWhiteSpace(annotation.Content))
                    .Select(annotation => new AcrfFreeTextAnnotation(page.Number, annotation.Content!.Trim())))
                .ToList();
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

        foreach (var variable in datasets.SelectMany(dataset => dataset.Variables ?? []))
        {
            if (string.IsNullOrWhiteSpace(variable.VariableName))
                continue;

            var pattern = $"(?<![\\p{{L}}\\p{{N}}_]){Regex.Escape(variable.VariableName)}(?![\\p{{L}}\\p{{N}}_])";
            variable.Pages = FormatAnnotationPages(
                annotations.Where(annotation => Regex.IsMatch(annotation.Content, pattern, RegexOptions.IgnoreCase)));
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

            var pattern = string.Equals(condition.Value.Field, "QNAM", StringComparison.OrdinalIgnoreCase)
                ? BuildSupplementalQualifierAnnotationPattern(condition.Value.Value, valueLevel.Dataset)
                : BuildValueLevelConditionPattern(condition.Value.Field, condition.Value.Value);
            valueLevel.Pages = FormatAnnotationPages(
                annotations.Where(annotation => Regex.IsMatch(annotation.Content, pattern, RegexOptions.IgnoreCase)));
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
    private async Task RollbackSdtmImportAsync(bool transactionActive)
    {
        if (!transactionActive)
            return;

        try
        {
            await _sqlSugar.Ado.RollbackTranAsync();
        }
        finally
        {
            await _lookupStore.RefreshAllAsync();
        }
    }

    private async Task<List<ValueLevel>> BuildSdtmValueLevelsAsync(
        IReadOnlyCollection<SdtmXptImportResult> parsedFiles,
        int projectId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var datasetNames = parsedFiles.Select(file => file.Name).ToList();
        if (datasetNames.Count == 0)
            return [];

        var datasets = await _sqlSugar.Queryable<Dataset>()
            .Where(dataset => dataset.ProjectId == projectId
                              && dataset.CdiscDataType == CdiscDataType.Sdtm
                              && datasetNames.Contains(dataset.Name))
            .OrderByDescending(dataset => dataset.Id)
            .ToListAsync();
        var datasetByName = datasets
            .Where(dataset => !string.IsNullOrWhiteSpace(dataset.Name))
            .GroupBy(dataset => dataset.Name!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var variables = await _sqlSugar.Queryable<Variable>()
            .Where(variable => variable.ProjectId == projectId && variable.CdiscDataType == CdiscDataType.Sdtm)
            .OrderByDescending(variable => variable.Id)
            .ToListAsync();
        var variableByDatasetAndName = variables
            .Where(variable => !string.IsNullOrWhiteSpace(variable.DatasetName)
                               && !string.IsNullOrWhiteSpace(variable.VariableName))
            .GroupBy(variable => $"{variable.DatasetName}.{variable.VariableName}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var codeLists = await _sqlSugar.Queryable<CodeList>()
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

    [RelayCommand]
    private async Task DeleteProjectData()
    {
       await  _datasetService.DeleteDatasetsByProjectIdAsync(CurrentProject?.Id??0);
       WeakReferenceMessenger.Default.Send(
           new DefineDataChangedMessage(DefineDataChangeReason.DataRebuilt));
       _messageService.Success($"Delete {CurrentProject?.ProjectCode} dataset(s) successfully");
    }

    public override Task OnNavigatedToAsync(NavigationContext navigationContext)
    {
        CurrentProject = _currentProjectService.CurrentProject;
        LoadFiles();
        return Task.CompletedTask;
    }

    public override Task<bool> IsNavigationTargetAsync(NavigationContext navigationContext)
    {
        return Task.FromResult(true);
    }

    public override Task OnNavigatedFromAsync(NavigationContext navigationContext) => Task.CompletedTask;

    private void LoadFiles()
    {
        Files.Clear();
        if (CurrentProject == null)
            return;

        var files = _files.Query()
            .Where(x => x.ProjectId == CurrentProject.Id && x.FileType == SelectedFileType)
            .OrderByDescending(x => x.UploadedAt)
            .ToList();

        foreach (var file in files)
        {
            Files.Add(file);
        }
        
    }
}

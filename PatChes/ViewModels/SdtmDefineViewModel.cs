using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using System.Xml.Xsl;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using AtomUI;
using AtomUI.Desktop.Controls;
using AtomUI.Theme.Resources;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using Avalonia.Collections;
using PatChes.Controls.Toggles;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.Utils;
using PatChes.Validations;
using PatChes.ViewModels.Defines;
using PatChes.ViewModels.Dialogs;
using PatChes.Views;
using PatChes.Views.Defines;
using PatChes.Views.Dialogs;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using PatChes.Messages;
using DynamicData;
using DynamicData.Alias;
using DynamicData.Binding;
using AsyncNavigation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using PatChes.Models.Settings;
using ReactiveUI;
using SqlSugar;

namespace PatChes.ViewModels;

public partial class SdtmDefineViewModel : ViewModelBase, IDisposable
{
    private readonly ISqlSugarClient _sqlSugar;
    private readonly IRegionManager _regionManager;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly IDefineExcelExportService _defineExcelExportService;
    private readonly IDefineExcelImportService _defineExcelImportService;
    private readonly IDefineXmlExportService _defineXmlExportService;
    private readonly IDatasetService _datasetService;
    private readonly IDialogHostService _dialogHostService;
    private readonly ISdtmDefineSpecImportService _sdtmDefineSpecImportService;
    private readonly ILookupStore? _lookupStore;
    private readonly AcrfPreviewService _acrfPreviewService;
    private readonly IMessageService _messageService;
    private readonly INotificationService _notificationService;
    private const string DefineRegionName = "SdtmDefineRegion";
    private static readonly TimeSpan FallbackMotionDurationMid = TimeSpan.FromMilliseconds(200);
    private CancellationTokenSource? _pendingNavigateCts;
    private bool IsImportingDefine => ImportDefineExcelCommand.IsRunning || _sdtmDefineSpecImportService.IsImporting;
    private bool IsClearingProject => DeleteProjectDataCommand.IsRunning || _sdtmDefineSpecImportService.IsClearingProject;

    private readonly CdiscDataType _cdiscDataType = CdiscDataType.Sdtm;
    public AvaloniaList<SegmentedOption> SegmentedItems { get; } =
    [
        new("Datasets"),
        new("Variables"),
        new("ValueLevels", "Value Levels"),
        new("CodeLists", "Code Lists"),
        new("Terms"),
        new("Methods"),
        new("Comments"),
        new("Dictionaries"),
        new("Documents"),
        new("Define Issues")
    ];
    
    
    [ObservableProperty]
    private SegmentedOption? _selectedSegmentedItem;
    

    [ObservableProperty]
    private Dataset? _selectedDataset;
    
    [ObservableProperty]
    private Dataset? _selectedVariable;
    

    public SdtmDefineViewModel(ISqlSugarClient sqlSugar,
        IRegionManager regionManager,
        ICurrentProjectService currentProjectService,
        IDefineExcelExportService defineExcelExportService,
        IDefineExcelImportService defineExcelImportService,
        IDefineXmlExportService defineXmlExportService,
        AcrfPreviewService acrfPreviewService,
        IMessageService messageService,
        INotificationService notificationService,
        IDatasetService datasetService,
        IDialogHostService dialogHostService,
        ISdtmDefineSpecImportService sdtmDefineSpecImportService,
        ILookupStore? lookupStore = null)
    {
        _sqlSugar = sqlSugar;
        _regionManager = regionManager;
        _currentProjectService = currentProjectService;
        _defineExcelExportService = defineExcelExportService;
        _defineExcelImportService = defineExcelImportService;
        _defineXmlExportService = defineXmlExportService;
        _acrfPreviewService = acrfPreviewService;
        _messageService = messageService;
        _notificationService = notificationService;
        _datasetService = datasetService;
        _dialogHostService = dialogHostService;
        _sdtmDefineSpecImportService = sdtmDefineSpecImportService;
        _lookupStore = lookupStore;
        SelectedSegmentedItem = SegmentedItems[0];
        // _sqlSugar.CodeFirst.InitTables<Comment>();
        // _sqlSugar.CodeFirst.InitTables<Variable>();
    }

    
    
    

    [RelayCommand]
    private async Task ExportDefineExcelAsync()
    {
        if (_currentProjectService.CurrentProject == null)
        {
            _messageService.Error("Please select a project before exporting");
            return;
        }

        if (AtomUI.Desktop.Controls.Window.GetMainWindow() is not MainWindow mainWindow)
            return;

        var file = await mainWindow.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Define Excel",
            SuggestedFileName = $"define-{DateTime.Now:yyyy-MM-ddTHH-mm-ss-fff}.xlsx",
            DefaultExtension = "xlsx",
            FileTypeChoices = [new FilePickerFileType("Excel File") { Patterns = ["*.xlsx"] }]
        });
        if (file == null || _currentProjectService.CurrentProject is not { } project)
            return;

        var dataType = _currentProjectService.CdiscDataType;
        using var loading = _messageService.Loading(UiText.Get(UiTextKey.ExportingDefineExcel));
        try
        {
            await using var outputStream = await file.OpenWriteAsync();
            await _defineExcelExportService.ExportAsync(outputStream, project, dataType);
            loading.Success("Define Excel exported successfully");
        }
        catch (Exception exception)
        {
            loading.Close(() => _notificationService.Error($"Export Define Excel failed: {exception.Message}"));
        }
    }

    [RelayCommand]
    private async Task ImportDefineExcelAsync()
    {
        if (_currentProjectService.CurrentProject == null)
        {
            _messageService.Error("Please select a project before importing");
            return;
        }

        if (IsClearingProject)
        {
            _notificationService.Warning(UiText.Get(UiTextKey.ProjectClearInProgress));
            return;
        }

        if (AtomUI.Desktop.Controls.Window.GetMainWindow() is not MainWindow mainWindow)
            return;

        var files = await mainWindow.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Define Excel",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Excel File") { Patterns = ["*.xlsx"] }]
        });
        var file = files.FirstOrDefault();
        if (file == null || _currentProjectService.CurrentProject is not { } project)
            return;

        if (IsClearingProject)
        {
            _notificationService.Warning(UiText.Get(UiTextKey.ProjectClearInProgress));
            return;
        }

        var projectId = project.Id;
        var dataType = _currentProjectService.CdiscDataType;
        using var loading = _messageService.Loading(UiText.Get(UiTextKey.ImportingDefineExcel));
        try
        {
            await using var inputStream = await file.OpenReadAsync();
            var result = await _defineExcelImportService.ImportAsync(inputStream, projectId, dataType);
            if (_currentProjectService.CurrentProject?.Id == projectId && _currentProjectService.CdiscDataType == dataType)
                WeakReferenceMessenger.Default.Send(new DefineDataChangedMessage(DefineDataChangeReason.DataRebuilt));

            loading.Close(() =>
            {
                _notificationService.Success(
                    $"Imported {result.DatasetCount} dataset(s), {result.VariableCount} variable(s), {result.ValueLevelCount} value level(s), {result.CodeListCount} codelist(s), {result.TermCount} term(s), {result.MethodCount} method(s), {result.CommentCount} comment(s), {result.DocumentCount} document(s) and {result.DictionaryCount} dictionary(ies)");
                if (result.Warnings.Count > 0)
                    _notificationService.Warning(string.Join(" ", result.Warnings));
            });
        }
        catch (Exception exception)
        {
            loading.Close(() => _notificationService.Error($"Import Define Excel failed: {exception.Message}"));
        }
    }

    [RelayCommand]
    private async Task DeleteProjectDataAsync()
    {
        if (_currentProjectService.CurrentProject is not { Id: > 0 } project)
            return;

        if (_sdtmDefineSpecImportService.IsClearingProject)
        {
            _notificationService.Warning(UiText.Get(UiTextKey.ProjectClearInProgress));
            return;
        }

        if (IsImportingDefine)
        {
            _notificationService.Warning(UiText.Get(UiTextKey.ClearProjectImportInProgress));
            return;
        }

        var projectId = project.Id;
        var projectCode = project.ProjectCode;
        var failureMessage = string.Format(UiText.Get(UiTextKey.ClearProjectFailed), projectCode);
        try
        {
            var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
            {
                { "Title", UiText.Get(UiTextKey.ClearProject) },
                { "Message", string.Format(UiText.Get(UiTextKey.ClearProjectPrompt), projectCode) }
            });
            if (result.Result != DialogButtonResult.OK || _currentProjectService.CurrentProject?.Id != projectId)
                return;

            using var clear = ImportDefineExcelCommand.IsRunning ? null : _sdtmDefineSpecImportService.TryBeginProjectClear();
            if (clear is null)
            {
                _notificationService.Warning(UiText.Get(_sdtmDefineSpecImportService.IsClearingProject
                    ? UiTextKey.ProjectClearInProgress
                    : UiTextKey.ClearProjectImportInProgress));
                return;
            }

            if (!await _datasetService.DeleteDatasetsByProjectIdAsync(projectId))
            {
                _notificationService.Error(failureMessage);
                return;
            }
        }
        catch (Exception exception)
        {
            _notificationService.Error(failureMessage, exception.Message);
            return;
        }

        if (_currentProjectService.CurrentProject?.Id == projectId)
            WeakReferenceMessenger.Default.Send(new DefineDataChangedMessage(DefineDataChangeReason.DataRebuilt));
        _notificationService.Success(string.Format(UiText.Get(UiTextKey.ClearProjectSuccess), projectCode));
    }

    [RelayCommand]
    private async Task PreviewDefineXmlAsync()
    {
        var currentProject = _currentProjectService.CurrentProject;
        if (currentProject == null)
        {
            _messageService.Error("Please select a project before previewing");
            return;
        }

        var dataType = _currentProjectService.CdiscDataType;
        DefinePreviewWindow? previewWindow = null;
        try
        {
            previewWindow = new DefinePreviewWindow(_acrfPreviewService, currentProject.Id);
            previewWindow.Show();

            var document = await Task.Run(async () =>
            {
                var xml = await _defineXmlExportService.GenerateXmlAsync(currentProject, dataType);
                return CreatePreviewDocument(xml, OperatingSystem.IsWindows());
            });
            previewWindow.SetDocument(document);
        }
        catch (Exception exception)
        {
            if (previewWindow?.IsClosed == true)
                return;
            previewWindow?.Close();
            _notificationService.Error($"Preview Define XML failed: {exception.Message}");
        }
    }

#pragma warning disable CS0618
    private static readonly Lazy<XslTransform> PreviewTransformer = new(CreatePreviewTransformer);

    internal static DefinePreviewWindow.PreviewDocument CreatePreviewDocument(string xml, bool webView2)
    {
        var acrfPageLinkPrefix = $"https://patches.invalid/acrf/{Guid.NewGuid():N}/";
        var html = TransformToHtml(xml, PreviewTransformer.Value)
            .Replace(PreviewAcrfPageLinkPlaceholder, acrfPageLinkPrefix, StringComparison.Ordinal);
        return DefinePreviewWindow.PreviewDocument.Create(html, webView2, acrfPageLinkPrefix);
    }

    private static XslTransform CreatePreviewTransformer()
    {
        using var xslStream = AssetLoader.Open(new Uri("avares://PatChes/Assets/define2-1-0.xsl"));
        using var xslReader = XmlReader.Create(xslStream);
        return LoadTransformer(xslReader, forPreview: true);
    }

    internal static string TransformToHtml(string xml, string xsl, string? acrfPageLinkPrefix = null)
    {
        using var xslReader = XmlReader.Create(new StringReader(xsl));
        var html = TransformToHtml(xml, LoadTransformer(xslReader, acrfPageLinkPrefix != null));
        return acrfPageLinkPrefix == null
            ? html
            : html.Replace(PreviewAcrfPageLinkPlaceholder, acrfPageLinkPrefix, StringComparison.Ordinal);
    }

    private static XslTransform LoadTransformer(XmlReader reader, bool forPreview)
    {
        // XslTransform interprets XSLT 1.0 without runtime IL generation under NativeAOT.
        var transformer = new XslTransform();
        if (forPreview)
        {
            // Add the preview-only link while the original DocumentRef/leaf identity is still available.
            // Matching rendered hrefs would confuse different leaves that point to the same filename.
            var stylesheet = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            XNamespace xsl = "http://www.w3.org/1999/XSL/Transform";
            var root = stylesheet.Root!;
            var hyperlink = root.Elements(xsl + "template")
                .Single(element => (string?)element.Attribute("name") == "displayHyperlink");
            var choices = hyperlink.Element(xsl + "choose")!;
            choices.AddBeforeSelf(new XElement(xsl + "variable", new XAttribute("name", "patchesPage"),
                new XAttribute("select", "substring-after($anchor, '#page=')")));
            choices.AddFirst(new XElement(xsl + "when", new XAttribute("test", """
                self::def:PDFPageRef and normalize-space(@Type) = $REFTYPE_PHYSICALPAGE
                and ../@leafID = $g_MetaDataVersion/def:AnnotatedCRF/def:DocumentRef/@leafID
                and ../@leafID = $g_seqleafs/@ID and starts-with($anchor, '#page=')
                and translate($patchesPage, '0123456789', '') = '' and number($patchesPage) > 0
                and number($patchesPage) <= 2147483647
                """), new XElement("a", new XAttribute("href", "{concat('https://patches.invalid/acrf-preview/', $patchesPage)}"),
                new XElement(xsl + "value-of", new XAttribute("select", "$title"))), new XElement(xsl + "text", " ")));
            using var previewReader = XmlReader.Create(new StringReader(stylesheet.ToString(SaveOptions.DisableFormatting)));
            transformer.Load(previewReader, resolver: null);
        }
        else
        {
            transformer.Load(reader, resolver: null);
        }
        return transformer;
    }

    private static string TransformToHtml(string xml, XslTransform transformer)
    {
        using var xmlReader = XmlReader.Create(new StringReader(xml));
        var document = new XPathDocument(xmlReader);
        using var output = new MemoryStream();
        using (var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true))
        {
            transformer.Transform(document, null, writer, resolver: null);
        }

        return Encoding.UTF8.GetString(output.ToArray());
    }
#pragma warning restore CS0618

    private const string DefineXslFileName = "define2-1-0.xsl";
    private const string PreviewAcrfPageLinkPlaceholder = "https://patches.invalid/acrf-preview/";

    /// <summary>
    /// 把 define2-1-0.xsl 复制到导出的 xml 所在目录；该目录里已经有同名文件时不覆盖。
    /// </summary>
    private static void CopyStyleSheet(string? xmlPath)
    {
        if (string.IsNullOrWhiteSpace(xmlPath))
            return;

        var directory = Path.GetDirectoryName(xmlPath);
        if (string.IsNullOrWhiteSpace(directory))
            return;

        var targetPath = Path.Combine(directory, DefineXslFileName);
        if (File.Exists(targetPath))
            return;

        using var xslStream = AssetLoader.Open(new Uri("avares://PatChes/Assets/define2-1-0.xsl"));
        using var targetStream = File.Create(targetPath);
        xslStream.CopyTo(targetStream);
    }

    [RelayCommand]
    private async Task ExportDefineXmlAsync()
    {
        if (_currentProjectService.CurrentProject == null)
        {
            _messageService.Error("Please select a project before exporting");
            return;
        }

        if (AtomUI.Desktop.Controls.Window.GetMainWindow() is not MainWindow mainWindow)
            return;

        var file = await mainWindow.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Define XML",
            SuggestedFileName = $"define-{DateTime.Now:yyyy-MM-ddTHH-mm-ss-fff}.xml",
            DefaultExtension = "xml",
            FileTypeChoices = [new FilePickerFileType("XML File") { Patterns = ["*.xml"] }]
        });
        if (file == null || _currentProjectService.CurrentProject is not { } project)
            return;

        var dataType = _currentProjectService.CdiscDataType;
        using var loading = _messageService.Loading(UiText.Get(UiTextKey.ExportingDefineXml));
        try
        {
            string? styleSheetWarning = null;
            await using (var outputStream = await file.OpenWriteAsync())
            {
                outputStream.SetLength(0);
                await _defineXmlExportService.ExportAsync(outputStream, project, dataType);
            }

            // xml-stylesheet 指向同目录的样式表，浏览器直接打开 XML 时需要它。
            try
            {
                var path = file.Path.LocalPath;
                await Task.Run(() => CopyStyleSheet(path));
            }
            catch (Exception exception)
            {
                styleSheetWarning = $"Define XML exported, but copying {DefineXslFileName} failed: {exception.Message}";
            }

            if (styleSheetWarning != null)
                _notificationService.Warning(styleSheetWarning);
            loading.Success("Define XML exported successfully");
        }
        catch (Exception exception)
        {
            loading.Close(() => _notificationService.Error($"Export Define XML failed: {exception.Message}"));
        }
    }

    partial void OnSelectedSegmentedItemChanged(SegmentedOption? value)
    {
        if (value is not { Value: string header } || string.IsNullOrWhiteSpace(header))
            return;
        if (!_regionManager.TryGetRegion(DefineRegionName, out _))
            return;

        _pendingNavigateCts?.Cancel();
        _pendingNavigateCts?.Dispose();
        var cts = new CancellationTokenSource();
        _pendingNavigateCts = cts;
        Dispatcher.UIThread.Post(
            () => _ = NavigateAfterSegmentedMotionAsync(header, cts.Token),
            DispatcherPriority.Loaded);
    }

    private async Task NavigateAfterSegmentedMotionAsync(string header, CancellationToken token)
    {
        try
        {
            var delay = GetMotionDurationMid();
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, token);

            if (token.IsCancellationRequested)
                return;
            if (!_regionManager.TryGetRegion(DefineRegionName, out _))
                return;

            await _regionManager.RequestNavigateAsync(DefineRegionName, header, cancellationToken: token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static TimeSpan GetMotionDurationMid()
    {
        var app = Application.Current;
        if (app?.TryGetResource(SharedTokenKind.MotionDurationMid, app.ActualThemeVariant, out var value) == true)
        {
            return value switch
            {
                TimeSpan duration => duration,
                _ => FallbackMotionDurationMid
            };
        }

        return FallbackMotionDurationMid;
    }
    
    public override async Task OnNavigatedToAsync(NavigationContext context)
    {
        await base.OnNavigatedToAsync(context);
        _lookupStore?.EnsureLoadedForCurrentProject();
        if (SelectedSegmentedItem is not { Value: string header } || string.IsNullOrWhiteSpace(header))
            return;
        if (!_regionManager.TryGetRegion(DefineRegionName, out _))
            return;

        // Coming back from FileView does not re-enter the inner Datasets/Variables/… region.
        // Re-request the current page so it gets OnNavigatedToAsync (IsPageActive, PropertyChanged).
        await _regionManager.RequestNavigateAsync(DefineRegionName, header);
    }

    [RelayCommand]
    private async Task Load()
    {
        // var list = XmlParser.GetDatasetFromXml(@"C:\Users\zhi\Documents\Pinnacle 21 Community\configs\2508.1\SDTM-IG 3.4 (FDA).xml");
        // var connectionWithAttr = _sqlSugar.AsTenant().GetConnectionWithAttr<DatasetTemplate>();
        // await connectionWithAttr.InsertNav(list).Include(o=>o.Variables).ExecuteCommandAsync();
    }
    
    public void Dispose()
    {
        _pendingNavigateCts?.Cancel();
        _pendingNavigateCts?.Dispose();
        _pendingNavigateCts = null;
    }
    
}
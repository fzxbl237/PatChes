using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Xml;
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
using AtomUI.Theme.Configuration;
using AtomUI.Theme.Schema;
using Avalonia.Collections;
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
    private readonly IMessageService _messageService;
    private readonly INotificationService _notificationService;
    private const string DefineRegionName = "SdtmDefineRegion";
    private static readonly TimeSpan FallbackMotionDurationMid = TimeSpan.FromMilliseconds(200);
    private CancellationTokenSource? _pendingNavigateCts;
    private bool _isDefineExcelImporting;

    public ThemeConfig SegmentedConfig { get; }

    private readonly CdiscDataType _cdiscDataType = CdiscDataType.Sdtm;
    public AvaloniaList<TabItemData> TabStripItemDataSource { get; set; } = [
        new(){Header = "Datasets"},
        new(){Header = "Variables"},
        new(){Header = "ValueLevels"},
        new(){Header = "CodeLists"},  
        new(){Header = "Terms"},
        new(){Header = "Methods"},      
        new(){Header = "Comments"},
        new(){Header = "Dictionaries"},  
        new(){Header = "Documents"},
        new(){Header = "Define Issues"}
    ];
    
    public AvaloniaList<SegmentedItem> SegmentedItems{ get; set; } = [
        new(){Content = "Datasets"},
        new(){Content = "Variables"},
        new(){Content = "ValueLevels"},
        new(){Content = "CodeLists"},  
        new(){Content = "Terms"},
        new(){Content = "Methods"},      
        new(){Content = "Comments"},
        new(){Content = "Dictionaries"},  
        new(){Content = "Documents"},
        new(){Content = "Define Issues"}
    ];
    
    
    [ObservableProperty]
    private SegmentedItem? _selectedSegmentedItem;
    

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
        IMessageService messageService,
        INotificationService notificationService)
    {
        _sqlSugar = sqlSugar;
        _regionManager = regionManager;
        _currentProjectService = currentProjectService;
        _defineExcelExportService = defineExcelExportService;
        _defineExcelImportService = defineExcelImportService;
        _defineXmlExportService = defineXmlExportService;
        _messageService = messageService;
        _notificationService = notificationService;
        SegmentedConfig = BuildControlConfig(ControlAlgorithmMode.Global);
        // _sqlSugar.CodeFirst.InitTables<Comment>();
        // _sqlSugar.CodeFirst.InitTables<Variable>();
    }

    private static ThemeConfig BuildControlConfig(ControlAlgorithmMode algorithm)
    {
        return new ThemeConfigBuilder()
            .WithControl(
                new ControlTokenIdentity("AtomUI", "Segmented"),
                new ControlThemeConfigBuilder()
                    .WithAlgorithm(algorithm)
                    .WithToken("ItemActiveBg","#00000000")
                    // .WithToken("ItemSelectedBg","#000000")
                    .WithToken("TrackBg","#ffffff")
                    .WithToken("ItemSelectedBg","#516891")
                    .WithToken("ItemSelectedColor","#ffffff")
                    // .WithToken("ItemSelectedColor","#ffffff")
                    .WithToken("ItemHoverBg","#00000000")
                    .Build())
            .Build();
    }
    
    
    

    [RelayCommand]
    private async Task ExportDefineExcelAsync()
    {
        if (_currentProjectService.CurrentProject == null)
        {
            _messageService.Error("Please select a project before exporting");
            return;
        }

        var topLevel = TopLevel.GetTopLevel(AtomUI.Desktop.Controls.Window.GetMainWindow());
        if (topLevel == null)
            return;

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Define Excel",
            SuggestedFileName = $"define-{DateTime.Now:yyyy-MM-ddTHH-mm-ss-fff}.xlsx",
            DefaultExtension = "xlsx",
            FileTypeChoices = [new FilePickerFileType("Excel File") { Patterns = ["*.xlsx"] }]
        });
        if (file == null)
            return;

        try
        {
            await using var outputStream = await file.OpenWriteAsync();
            await _defineExcelExportService.ExportAsync(outputStream);
            _messageService.Success("Define Excel exported successfully");
        }
        catch (Exception exception)
        {
            _notificationService.Error($"Export Define Excel failed: {exception.Message}");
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

        if (_isDefineExcelImporting)
            return;

        var topLevel = TopLevel.GetTopLevel(AtomUI.Desktop.Controls.Window.GetMainWindow());
        if (topLevel == null)
            return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Define Excel",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Excel File") { Patterns = ["*.xlsx"] }]
        });
        var file = files.FirstOrDefault();
        if (file == null)
            return;

        try
        {
            _isDefineExcelImporting = true;
            await using var inputStream = await file.OpenReadAsync();
            var result = await _defineExcelImportService.ImportAsync(inputStream);
            WeakReferenceMessenger.Default.Send(new DefineDataChangedMessage(DefineDataChangeReason.DataRebuilt));
            _notificationService.Success(
                $"Imported {result.DatasetCount} dataset(s), {result.VariableCount} variable(s), {result.ValueLevelCount} value level(s), {result.CodeListCount} codelist(s), {result.TermCount} term(s), {result.MethodCount} method(s), {result.CommentCount} comment(s), {result.DocumentCount} document(s) and {result.DictionaryCount} dictionary(ies)");
            if (result.Warnings.Count > 0)
                _notificationService.Warning(string.Join(" ", result.Warnings));
        }
        catch (Exception exception)
        {
            _notificationService.Error($"Import Define Excel failed: {exception.Message}");
        }
        finally
        {
            _isDefineExcelImporting = false;
        }
    }

    [RelayCommand]
    private async Task PreviewDefineXmlAsync()
    {
        if (_currentProjectService.CurrentProject == null)
        {
            _messageService.Error("Please select a project before previewing");
            return;
        }

        try
        {
            var previewWindow = new DefinePreviewWindow();
            previewWindow.Show();

            var xml = await _defineXmlExportService.GenerateXmlAsync();
            var xsl = LoadPreviewXsl();
            var html = await Task.Run(() => TransformToHtml(xml, xsl));
            previewWindow.SetHtml(html);
        }
        catch (Exception exception)
        {
            _notificationService.Error($"Preview Define XML failed: {exception.Message}");
        }
    }

    private static string LoadPreviewXsl()
    {
        using var xslStream = AssetLoader.Open(new Uri("avares://PatChes/Assets/define2-1-0.xsl"));
        using var reader = new StreamReader(xslStream);
        return reader.ReadToEnd();
    }

    private static string TransformToHtml(string xml, string xsl)
    {
        var transformer = new XslCompiledTransform();
        using var xslReader = XmlReader.Create(new StringReader(xsl));
        using var xmlReader = XmlReader.Create(new StringReader(xml));
        using var output = new StringWriter();
        transformer.Load(xslReader);
        transformer.Transform(xmlReader, null, output);
        return output.ToString();
    }

    private const string DefineXslFileName = "define2-1-0.xsl";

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

        var topLevel = TopLevel.GetTopLevel(AtomUI.Desktop.Controls.Window.GetMainWindow());
        if (topLevel == null)
            return;

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Define XML",
            SuggestedFileName = $"define-{DateTime.Now:yyyy-MM-ddTHH-mm-ss-fff}.xml",
            DefaultExtension = "xml",
            FileTypeChoices = [new FilePickerFileType("XML File") { Patterns = ["*.xml"] }]
        });
        if (file == null)
            return;

        try
        {
            await using var outputStream = await file.OpenWriteAsync();
            outputStream.SetLength(0);
            await _defineXmlExportService.ExportAsync(outputStream);

            // xml 里的 xml-stylesheet 指向同目录的 define2-1-0.xsl，样式表要一起导出到同一个文件夹，
            // 浏览器直接打开 xml 才能渲染成 define 报表。
            try
            {
                CopyStyleSheet(file.Path.LocalPath);
            }
            catch (Exception exception)
            {
                _notificationService.Warning(
                    $"Define XML exported, but copying {DefineXslFileName} failed: {exception.Message}");
            }

            _messageService.Success("Define XML exported successfully");
        }
        catch (Exception exception)
        {
            _notificationService.Error($"Export Define XML failed: {exception.Message}");
        }
    }

    partial void OnSelectedSegmentedItemChanged(SegmentedItem? value)
    {
        if (value is not { Content: string header } || string.IsNullOrWhiteSpace(header))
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
        if (SelectedSegmentedItem is not { Content: string header } || string.IsNullOrWhiteSpace(header))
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
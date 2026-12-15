using System.Collections.ObjectModel;
using AsyncNavigation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Avalonia;
using AsyncNavigation.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LiteDB;
using Microsoft.Extensions.DependencyInjection;
using PatChes.Controls.Arc;
using PatChes.Controls.DataGrid;
using PatChes.Controls.TableView;
using PatChes.Controls.Toggles;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.ViewModels;
using PatChes.ViewModels.Dialogs;
using PatChes.Views;
using PatChes.Views.Dialogs;
using Pinnacle21.Validator.Api.Model;
using SqlSugar;
using AtomButton = AtomUI.Desktop.Controls.Button;
using AtomButtonType = AtomUI.Desktop.Controls.ButtonType;
using AtomCheckBox = AtomUI.Desktop.Controls.CheckBox;
using AtomComboBox = AtomUI.Desktop.Controls.ComboBox;
using AtomDialog = AtomUI.Desktop.Controls.Dialog;
using AtomLineEdit = AtomUI.Desktop.Controls.LineEdit;
using AtomTag = AtomUI.Desktop.Controls.Tag;
using AtomTextArea = AtomUI.Desktop.Controls.TextArea;
using RecordTable = PatChes.Controls.TableView.TableView;
using TableViewColumn = PatChes.Controls.TableView.TableViewColumn;

namespace PatChes.Xpt.Tests;

[Collection(HeadlessUiCollection.Name)]
public class XptViewBindingTests(TrialDesignHeadlessFixture headless)
{
    [Fact]
    public Task CreateCellBinding_BindsRowValuesAndUpdatesWhenRowChanges() =>
        headless.Session.Dispatch(VerifyCellBinding, CancellationToken.None);

    private static void VerifyCellBinding()
    {
        var cell0 = new TableViewCell();
        var cell1 = new TableViewCell();
        var cellOutOfRange = new TableViewCell();

        using var sub0 = cell0.Bind(ContentControl.ContentProperty, XptView.CreateCellBinding(0));
        using var sub1 = cell1.Bind(ContentControl.ContentProperty, XptView.CreateCellBinding(1));
        using var subOut = cellOutOfRange.Bind(ContentControl.ContentProperty, XptView.CreateCellBinding(5));

        string?[] firstRow = ["STUDY-01", "VS", "SUBJ-001"];
        cell0.DataContext = firstRow;
        cell1.DataContext = firstRow;
        cellOutOfRange.DataContext = firstRow;

        Assert.Equal("STUDY-01", cell0.Content);
        Assert.Equal("VS", cell1.Content);
        Assert.Equal(string.Empty, cellOutOfRange.Content);

        string?[] secondRow = ["STUDY-02", null];
        cell0.DataContext = secondRow;
        cell1.DataContext = secondRow;

        Assert.Equal("STUDY-02", cell0.Content);
        Assert.Equal(string.Empty, cell1.Content);

        cell0.DataContext = null;
        Assert.Null(cell0.Content);
    }

    [Fact]
    public Task TableView_UsesSourceCollectionDirectlyWhenUnfiltered() =>
        headless.Session.Dispatch(VerifyUnfilteredCollection, CancellationToken.None);

    private static void VerifyUnfilteredCollection()
    {
        var rows = new ObservableCollection<IReadOnlyList<string?>>
        {
            new string?[] { "STUDY-01", "VS" }
        };
        var table = new PatChes.Controls.TableView.TableView();

        table.SourceItems = rows;

        Assert.Same(rows, table.ItemsSource);
        Assert.Equal(1, table.SourceItemCount);
        Assert.Equal(1, table.FilteredItemCount);

        rows.Add(new string?[] { "STUDY-02", "LB" });

        Assert.Same(rows, table.ItemsSource);
        Assert.Equal(2, table.SourceItemCount);
        Assert.Equal(2, table.FilteredItemCount);
    }

    [Fact]
    public async Task TableView_CombinesFiltersInSourceOrderAndClearsToOriginalCollection()
    {
        await headless.Session.Dispatch(() =>
        {
            string?[][] rows = [["VS", "B"], ["LB", "A"], ["vs", "A"], ["VS", "B"], ["VS", null]];
            var domain = new TableViewColumn
            {
                Header = "DOMAIN", Width = new GridLength(180), FilterValueSelector = item => ((string?[])item!)[0]!
            };
            var category = new TableViewColumn
            {
                Header = "CATEGORY", Width = new GridLength(180), FilterValueSelector = item => ((string?[])item!)[1] ?? ""
            };
            var table = new PatChes.Controls.TableView.TableView { SourceItems = rows, CanUserResizeColumns = true };
            var window = new Window { Width = 600, Height = 240, Content = table };
            try
            {
                table.Columns.Add(domain);
                table.Columns.Add(category);
                window.Show();
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var header = Assert.Single(table.GetVisualDescendants().OfType<TableViewColumnHeader>(), h => h.Column == domain);
                var headerView = Assert.Single(header.GetVisualDescendants().OfType<TableViewHeader>());
                var resizer = Assert.Single(header.GetVisualDescendants().OfType<Thumb>(), thumb => thumb.Name == "PART_Resizer");
                Assert.True(resizer.IsEffectivelyEnabled);
                var resizerHitArea = Assert.IsType<Border>(Assert.Single(resizer.GetVisualChildren()));
                Assert.Same(Brushes.Transparent, resizerHitArea.Background);
                Assert.Equal(header.Bounds.Height, resizerHitArea.Bounds.Height, precision: 0);
                Assert.Equal(header.Bounds.Width, resizer.Bounds.Right, precision: 0);
                var filterButton = Assert.IsType<Border>(Assert.Single(headerView.GetVisualDescendants().OfType<FilterGeometryIcon>()).GetVisualParent());
                var filterButtonRight = Assert.NotNull(filterButton.TranslatePoint(new Point(filterButton.Bounds.Width, 0), header));
                Assert.True(filterButtonRight.X <= resizer.Bounds.Left);
                var dragStart = Assert.NotNull(header.TranslatePoint(new Point(header.Bounds.Width - 1, 2), window));
                var dragEnd = new Point(dragStart.X + 32, dragStart.Y);
                window.MouseDown(dragStart, MouseButton.Left);
                window.MouseMove(dragEnd, RawInputModifiers.LeftMouseButton);
                window.MouseUp(dragEnd, MouseButton.Left);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.Equal(212, domain.ActualWidth, precision: 0);

                domain.SetFilter(["VS"]);
                Assert.Equal(new[] { rows[0], rows[2], rows[3], rows[4] }, table.ItemsSource!.Cast<string?[]>());
                category.SetFilter(["B", ""]);
                Assert.Equal(new[] { rows[0], rows[3], rows[4] }, table.ItemsSource!.Cast<string?[]>());
                Assert.Equal(2, table.ActiveFilterCount);
                Assert.Equal(5, table.SourceItemCount);
                Assert.Equal(3, table.FilteredItemCount);
                Assert.Equal(new[] { rows[0], rows[2], rows[3], rows[4] }, table.GetFilterContextItems(category).Cast<string?[]>());

                var template = table.Template;
                table.Template = new FuncControlTemplate<RecordTable>((_, _) => new Border());
                window.UpdateLayout();
                table.Template = template;
                window.UpdateLayout();
                var rebuilt = Assert.Single(table.GetVisualDescendants().OfType<TableViewColumnHeader>(), h => h.Column == domain);
                Assert.NotSame(header, rebuilt);
                var filterHeader = Assert.Single(rebuilt.GetVisualDescendants().OfType<TableViewHeader>());
                Assert.Equal("DOMAIN", Assert.Single(filterHeader.GetVisualDescendants().OfType<TextBlock>()).Text);
                var filterIcon = Assert.Single(filterHeader.GetVisualDescendants().OfType<FilterGeometryIcon>());
                Assert.Same(ThemeBrushes.Link, filterIcon.Fill);

                category.ClearFilter();
                Assert.Equal(4, table.FilteredItemCount);
                table.ClearAllFilters();
                Assert.Same(rows, table.ItemsSource);
                Assert.Equal(0, table.ActiveFilterCount);
                Assert.Equal(5, table.FilteredItemCount);
                Assert.Same(ThemeBrushes.MutedText, filterIcon.Fill);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task XptViewModel_CancelsReplacedAndDepartedLoadsWithoutRestoringOldRows()
    {
        await headless.Session.Dispatch(() =>
        {
            using var stream = new MemoryStream();
            using var database = new LiteDatabase(stream);
            var reader = new ControlledXptReader();
            var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
            var viewModel = new XptViewModel(database, reader, project);
            _ = viewModel.OnNavigatedToAsync(null!);

            viewModel.SelectedFile = new ProjectFile { FileName = "slow.xpt" };
            viewModel.SelectedFile = new ProjectFile { FileName = "current.xpt" };
            Assert.True(reader.Loads[0].Token.IsCancellationRequested);
            string?[][] currentRows = [["first"], ["second"]];
            reader.Loads[1].Completion.SetResult(new SdtmXptDataResult(["TERM"], currentRows));
            Dispatcher.UIThread.RunJobs();
            Assert.Same(currentRows, viewModel.Rows);
            Assert.False(viewModel.IsLoading);

            reader.Loads[0].Completion.SetResult(new SdtmXptDataResult(["STALE"], [["old"]]));
            Dispatcher.UIThread.RunJobs();
            Assert.Same(currentRows, viewModel.Rows);
            Assert.Equal(["TERM"], viewModel.Columns);

            viewModel.SelectedFile = new ProjectFile { FileName = "pending.xpt" };
            _ = viewModel.OnNavigatedFromAsync(null!);
            Assert.True(reader.Loads[2].Token.IsCancellationRequested);
            reader.Loads[2].Completion.SetResult(new SdtmXptDataResult(["STALE"], [["old"]]));
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(viewModel.Rows);
            Assert.Empty(viewModel.Columns);
            Assert.False(viewModel.IsLoading);
        }, CancellationToken.None);
    }

    [Fact]
    public Task XptPreviewDoesNotMaterializeAllRowsOnOpen() =>
        headless.Session.Dispatch(async () =>
        {
            using var stream = new MemoryStream();
            using var database = new LiteDatabase(stream);
            var projects = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
            var reader = new SdtmXptImportService(database, null!);
            var vm = new XptViewModel(database, reader, projects);
            await vm.OnNavigatedToAsync(null!);
            var file = new ProjectFile { FileName = "test.xpt", StorageId = ObjectId.NewObjectId() };
            const int count = 20003;
            using var xpt = CreatePreviewFile(count);
            file.Size = xpt.Length;
            database.FileStorage.Upload(file.StorageId.ToString(), file.FileName, xpt);
            vm.SelectedFile = file;
            await Until(() => !vm.IsLoading);
            Assert.Equal(["ID", "GROUP"], vm.Columns);
            Assert.Equal(count, vm.Rows.Count);
            var rows = Assert.IsType<XptPreviewRows>(vm.Rows);
            Assert.Equal(0, rows.LoadedRowCount);
            Assert.Equal(0, rows.CachedPageCount);
            var first = rows[0];
            await Until(() => first[0] != null);
            Assert.Equal("R000000", first[0]);
            Assert.Null(first[1]);
            Assert.Equal(128, rows.LoadedRowCount);
            Assert.Equal("R000127", rows[127][0]);
            var last = rows[^1];
            await Until(() => last[0] != null);
            Assert.Equal("R020002", last[0]);
            Assert.Equal(2, rows.CachedPageCount);
            Assert.Equal(128 + count % 128, rows.LoadedRowCount);
            for (var i = 1; i < 20; i++)
                _ = rows[i * 128];
            await Until(() => rows[19 * 128][0] != null);
            Assert.Equal(8, rows.CachedPageCount);
            Assert.InRange(rows.LoadedRowCount, 128, 1024);
            Assert.NotSame(first, rows[0]);
            await vm.OnNavigatedFromAsync(null!);
            Assert.Empty(vm.Rows);
            Assert.Equal(0, rows.CachedPageCount);
            Assert.Empty(rows[0]);
            Assert.Equal(0, rows.CachedPageCount);
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task XptPreviewReattachesWhileFirstPageIsPending() =>
        headless.Session.Dispatch(async () =>
        {
            using var xpt = CreatePreviewFile(300);
            var bytes = xpt.ToArray();
            var firstStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            var errors = new List<Exception>();
            var preview = new XptPreview(["ID", "GROUP"], 300, token =>
            {
                if (firstStarted.TrySetResult(token))
                {
                    if (!token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10)))
                        throw new TimeoutException("First page was not cancelled");
                    token.ThrowIfCancellationRequested();
                }
                return new Pinnacle21.Validator.Data.SasTransportDataSource(SourceOptions.FromFile("test.xpt"),
                    new Pinnacle21.Validator.Data.DataEntryFactory(), () => new MemoryStream(bytes, writable: false));
            });
            var rows = new XptPreviewRows(preview, default, errors.Add);
            var table = new RecordTable { SourceItems = rows };
            table.Columns.Add(new TableViewColumn { Header = "ID", Width = new GridLength(180), Binding = XptView.CreateCellBinding(0) });
            var window = new Window { Width = 640, Height = 360, Content = table };
            try
            {
                window.Show();
                window.UpdateLayout();
                var firstToken = await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
                table.SelectedIndex = 3;
                window.Content = null;
                Assert.True(firstToken.IsCancellationRequested);
                Assert.Equal(0, rows.CachedPageCount);
                window.Content = table;
                window.UpdateLayout();
                Assert.Equal(3, table.SelectedIndex);
                await Until(() =>
                {
                    window.UpdateLayout();
                    return table.GetVisualDescendants().OfType<TableViewCell>().Any(cell => Equals(cell.Content, "R000003"));
                });
                Assert.InRange(rows.LoadedRowCount, 1, 256);
                Assert.Empty(errors);
            }
            finally
            {
                window.Close();
            }
            Assert.Equal(0, rows.CachedPageCount);
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task XptPreviewFilterCannotSubmitWhileLoadingOrWithoutCandidates() =>
        headless.Session.Dispatch(() =>
        {
            var flyout = new ExcelFilterFlyout(new RecordTable(), new TableViewColumn());
            var root = Assert.IsType<StackPanel>(flyout.Content);
            var apply = root.Children.OfType<StackPanel>().SelectMany(panel => panel.Children)
                .OfType<AtomButton>().Single(button => Equals(button.Content, "确定"));
            Assert.False(apply.IsEnabled);
            flyout.RefreshValues([]);
            Assert.False(apply.IsEnabled);
            flyout.RefreshValues(["", "odd"]);
            Assert.True(apply.IsEnabled);
        }, CancellationToken.None);

    [Fact]
    public Task XptPreviewRendersLoadedCellsAndFiltersAcrossPagesInSourceOrder() =>
        headless.Session.Dispatch(async () =>
        {
            using var stream = new MemoryStream();
            using var database = new LiteDatabase(stream);
            var projects = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
            var vm = new XptViewModel(database, new SdtmXptImportService(database, null!), projects);
            var view = new XptView { DataContext = vm };
            var table = view.FindControl<RecordTable>("DataTable")!;
            var window = new Window { Width = 900, Height = 520, Content = view };
            try
            {
                await vm.OnNavigatedToAsync(null!);
                window.Show();
                var file = new ProjectFile { FileName = "ae.xpt", StorageId = ObjectId.NewObjectId() };
                const int count = 3002;
                using var xpt = CreatePreviewFile(count);
                database.FileStorage.Upload(file.StorageId.ToString(), file.FileName, xpt);
                vm.SelectedFile = file;
                await Until(() => !vm.IsLoading);
                var rows = Assert.IsType<XptPreviewRows>(vm.Rows);
                Assert.Same(rows, table.ItemsSource);
                await Until(() =>
                {
                    window.UpdateLayout();
                    return table.GetVisualDescendants().OfType<TableViewCell>().Any(cell => Equals(cell.Content, "R000000"));
                });
                Assert.InRange(rows.LoadedRowCount, 1, 256);
                var group = Assert.IsType<TableViewColumn>(table.Columns[1]);
                var id = Assert.IsType<TableViewColumn>(table.Columns[0]);
                var options = await rows.GetFilterValuesAsync(1, new Dictionary<int, IReadOnlySet<string>>(), default);
                Assert.Equal(["", "odd"], options);
                table.SelectedIndex = 4;
                group.SetFilter(["odd"]);
                await Until(() => table.FilteredItemCount == 2001);
                var filtered = Assert.IsType<XptPreviewRows>(table.ItemsSource);
                Assert.Equal(2, table.SelectedIndex);
                Assert.Equal(0, rows.CachedPageCount);
                var last = filtered[^1];
                await Until(() => last[0] != null);
                Assert.Equal("R003001", last[0]);
                Assert.Equal("R002999", filtered[^2][0]);
                Assert.Equal(1, table.ActiveFilterCount);
                var constrained = await rows.GetFilterValuesAsync(1, new Dictionary<int, IReadOnlySet<string>>
                {
                    [0] = new HashSet<string>(["R000000", "R003000"], StringComparer.OrdinalIgnoreCase)
                }, default);
                Assert.Equal([""], constrained);
                id.SetFilter(["R000000", "R003001"]);
                await Until(() => table.FilteredItemCount == 1);
                Assert.Equal(2, table.ActiveFilterCount);
                Assert.Equal(0, filtered.CachedPageCount);
                table.ClearAllFilters();
                Assert.Same(rows, table.ItemsSource);
                group.SetFilter([""]);
                table.ClearAllFilters();
                Assert.Equal(count, table.FilteredItemCount);
                group.SetFilter(["odd"]);
                vm.SelectedFile = new ProjectFile { StorageId = ObjectId.NewObjectId(), FileName = "missing.xpt" };
                await Until(() => !vm.IsLoading);
                Assert.Equal("无法读取 XPT 文件", vm.StatusText);
                Assert.Empty(vm.Rows);
                Assert.Equal(0, table.SourceItemCount);
                Assert.Equal(0, rows.CachedPageCount);
            }
            finally
            {
                await vm.OnUnloadAsync(default);
                window.Close();
            }
            return true;
        }, CancellationToken.None);

    private static async Task Until(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!ready())
            await Task.Delay(10, timeout.Token);
    }

    private static MemoryStream CreatePreviewFile(int count)
    {
        var stream = new MemoryStream();
        void Header(string name, string countText = "") => stream.Write(System.Text.Encoding.ASCII.GetBytes(
            ("HEADER RECORD*******" + name).PadRight(54).Insert(54, countText).PadRight(80)));
        Header("LIBRARY");
        Header("NAMESTR", "0002");
        foreach (var (name, offset) in new[] { ("ID", 0), ("GROUP", 16) })
        {
            var definition = new byte[140];
            definition[1] = 2;
            definition[5] = 16;
            definition[87] = (byte)offset;
            System.Text.Encoding.ASCII.GetBytes(name.PadRight(8), definition.AsSpan(8));
            stream.Write(definition);
        }
        stream.Write(new byte[40]);
        Header("OBS");
        for (var i = 0; i < count; i++)
        {
            var group = (i % 3) switch { 0 => "", 1 => "odd", _ => "ODD" };
            stream.Write(System.Text.Encoding.ASCII.GetBytes($"R{i:D6}".PadRight(16) + group.PadRight(16)));
        }
        while (stream.Position % 80 != 0)
            stream.WriteByte(32);
        stream.Position = 0;
        return stream;
    }

    private sealed class ControlledXptReader : ISdtmXptImportService
    {
        public List<(CancellationToken Token, TaskCompletionSource<SdtmXptDataResult?> Completion)> Loads { get; } = [];

        public Task<SdtmXptDataResult?> ReadDataAsync(ProjectFile file, CancellationToken cancellationToken = default)
        {
            var completion = new TaskCompletionSource<SdtmXptDataResult?>();
            Loads.Add((cancellationToken, completion));
            return completion.Task;
        }

        public Task<SdtmXptImportResult?> ImportAsync(ProjectFile file, SdtmXptImportOptions options,
            IProgress<SdtmXptImportProgress>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>> ReadDistinctValuesAsync(ProjectFile file, string variableName,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, string?>> ReadDistinctValuesWithDecodedValuesAsync(ProjectFile file,
            string variableName, string decodedValueVariableName, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, SdtmXptValueLevelDimension>?> ReadValueLevelDimensionsAsync(ProjectFile file,
            IReadOnlyList<SdtmXptValueLevelDimensionRequest> requests, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public Task ExcelFilterItem_CompiledTwoWayBinding_SynchronizesIsChecked() =>
        headless.Session.Dispatch(VerifyFilterItemBinding, CancellationToken.None);

    private static void VerifyFilterItemBinding()
    {
        var item = new ExcelFilterItem
        {
            Value = "VS",
            DisplayText = "VS",
            IsChecked = true
        };

        var checkBox = new CheckBox { DataContext = item };
        using var subscription = checkBox.Bind(
            ToggleButton.IsCheckedProperty,
            new Avalonia.Data.CompiledBinding(ExcelFilterFlyout.FilterItemIsCheckedPath)
            {
                Mode = Avalonia.Data.BindingMode.TwoWay
            });

        Assert.True(checkBox.IsChecked);

        item.IsChecked = false;
        Assert.False(checkBox.IsChecked);

        checkBox.IsChecked = true;
        Assert.True(item.IsChecked);
    }
}

[Collection(HeadlessUiCollection.Name)]
public sealed class XptValidationViewBindingTests(TrialDesignHeadlessFixture headless)
{
    [Fact]
    public Task SidebarOpensValidationSummaryAndSavesAnExplanationFromTheEditor() =>
        headless.Session.Dispatch(async () =>
        {
            const string region = "ContentRegion";
            const string explanation = "合成解释\n第二行";
            var issue = RowFinding("ts.xpt", 1);
            using var database = new ValidationDatabase();
            var store = database.OpenStore();
            var snapshot = new XptValidationSnapshot(Run(issue, RowFinding("ts.xpt", 2),
                issue with { Severity = DiagnosticType.Warning },
                issue with { Source = "dm.xpt" },
                issue with { RuleId = "OTHER-XPT" },
                issue with { IsDefine = true, Source = "define.xml", Record = null, RuleId = "DD0003" },
                issue with { IsDefine = true, Source = "define.xml", Record = null, RuleId = "DD0003", Message = "Different message" }),
                DateTimeOffset.UtcNow);
            await store.SaveAsync(1, CdiscDataType.Sdtm, snapshot, default);
            await store.SaveAsync(1, CdiscDataType.Adam, snapshot, default);
            await store.SaveAsync(2, CdiscDataType.Sdtm, snapshot with { Run = Run() }, default);
            var projects = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
            var registrations = new ServiceCollection();
            registrations.AddNavigationSupport(new NavigationOptions { LoadingIndicatorDelay = TimeSpan.Zero })
                .RegisterNavigation<OtherView, ViewModelBase>("Other");
            App.RegisterXptValidationNavigation(registrations);
            registrations.AddSingleton<ICurrentProjectService>(projects);
            registrations.AddSingleton<IXptValidationService>(new ControlledValidationService());
            registrations.AddSingleton<IDialogHostService>(ConfirmedValidationDialog.Instance);
            registrations.AddSingleton<IProjectConfigService>(NoOpProjectConfigService.Instance);
            registrations.AddSingleton<IXptValidationStore>(store);
            registrations.AddSingleton<IXptValidationSummaryStore>(store);
            using var services = registrations.BuildServiceProvider();
            var navigation = services.GetRequiredService<IRegionManager>();
            var group = Assert.Single(MainWindowViewModel.BuildSidebarItems(), item => item.Key == "File");
            Assert.DoesNotContain(group.Items, item => item.Key == "XptValidationSummary");
            var entry = Assert.Single(group.Items, item => item.Key == XptValidationViewModel.NavigationKey);
            Assert.Equal(UiText.Get(UiTextKey.XptValidationResults), entry.Label);
            group.IsExpanded = true;
            var sidebar = new Sidebar { ItemsSource = new[] { group } };
            ArcMotion.SetLevel(sidebar, ArcMotionLevel.Off);
            var host = new ContentControl();
            RegionManager.SetServiceProvider(host, services);
            RegionManager.SetRegionName(host, region);
            var window = new Window { Width = 1360, Height = 720, Content = new DockPanel { Children = { sidebar, host } } };
            DockPanel.SetDock(sidebar, Dock.Left);
            try
            {
                window.Show();
                Layout(window);
                Task<NavigationResult>? pending = null;
                sidebar.ItemInvoked += (_, args) => pending = navigation.RequestNavigateAsync(region, args.Item.Key!);
                sidebar.OnViewClicked(sidebar.RowOf(entry)!.Node);
                await AssertNavigationAsync(Assert.IsAssignableFrom<Task<NavigationResult>>(pending));
                Layout(window);
                var view = Assert.Single(host.GetVisualDescendants().OfType<XptValidationView>());
                var vm = Assert.IsType<XptValidationViewModel>(view.DataContext);
                var picker = Assert.IsType<SegmentedControl>(view.FindControl<SegmentedControl>("ViewModePicker"));
                var table = view.FindControl<RecordTable>("IssuesTable")!;
                var findingsTable = view.FindControl<RecordTable>("FindingsTable")!;
                var editor = view.FindControl<AtomTextArea>("ExplanationEditor")!;
                var save = view.FindControl<AtomButton>("SaveExplanationButton")!;
                var type = view.FindControl<AtomComboBox>("ValidationDataType")!;
                Assert.Equal(2, picker.ItemCount);
                Assert.Equal(XptValidationViewMode.Summary, vm.SelectedViewMode);
                Assert.True(table.IsEffectivelyVisible);
                Assert.False(findingsTable.IsEffectivelyVisible);
                Assert.Equal(6, table.SourceItemCount);
                Assert.Equal(7, vm.SummaryRows.Sum(row => row.Found));
                Assert.All(vm.SummaryRows.Take(2), row => Assert.Equal("Define.xml", row.SourceKind));
                var warning = Assert.Single(vm.SummaryRows, row => row.Key.Severity == DiagnosticType.Warning && row.Found == 1);
                Assert.Equal(new[] { UiTextKey.XptValidationSource, UiTextKey.XptValidationSourceKind, UiTextKey.XptValidationRule,
                    UiTextKey.XptValidationMessage, UiTextKey.XptValidationSeverity, UiTextKey.XptValidationSummaryFound,
                    UiTextKey.XptValidationExplanation }.Select(UiText.Get), table.Columns.Select(column => HeaderText(ColumnHeader(table, column)).Text));
                Assert.False(editor.IsEffectivelyVisible);
                Assert.All(table.Columns, column => Assert.IsType<TableViewColumn>(column));
                AssertSeverityTag(SummaryCell(warning, 4), "Warning", "warning");
                var totals = vm.SummaryTotalsText;
                Assert.NotNull(totals);
                var row = Assert.Single(vm.SummaryRows, item => item.Found == 2);
                var count = Assert.Single(SummaryCell(row, 5).GetVisualDescendants().OfType<TextBlock>());
                Assert.Equal("2", count.Text);
                Click(window, AssertSeverityTag(SummaryCell(row, 4), "Error", "error"));
                ApplyFilterFromHeader(window, table, 3, "diagnostic");
                Assert.Equal(5, table.FilteredItemCount);
                Assert.Same(row, vm.SelectedSummaryIssue);
                var typeColumn = Assert.IsType<TableViewColumn>(table.Columns[1]);
                typeColumn.SetFilter(["XPT"]);
                Assert.Equal(4, table.FilteredItemCount);
                var countColumn = Assert.IsType<TableViewColumn>(table.Columns[5]);
                countColumn.SetFilter([count.Text!]);
                Assert.Same(row, Assert.Single(table.ItemsSource!.Cast<XptValidationSummaryRow>()));
                Assert.Equal(totals, vm.SummaryTotalsText);
                Assert.Equal(6, table.SourceItemCount);
                var explanationColumn = Assert.IsType<TableViewColumn>(table.Columns[6]);
                explanationColumn.SetFilter([string.Empty]);
                Layout(window);
                Assert.Same(row, vm.SelectedSummaryIssue);
                Assert.True(editor.IsEffectivelyVisible);
                Assert.False(save.IsEffectivelyEnabled);
                editor.Text = explanation;
                Assert.Equal(explanation, row.Draft);
                Assert.Equal(1, table.FilteredItemCount);
                Assert.True(save.IsEffectivelyEnabled);
                Click(window, save);
                await Assert.IsAssignableFrom<Task>(vm.SaveExplanationCommand.ExecutionTask).WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(explanation, row.SavedExplanation);
                Assert.False(row.IsDirty);
                Assert.Equal(UiText.Get(UiTextKey.XptValidationExplanationSaved), vm.SaveStatusText);
                Assert.Equal(0, table.FilteredItemCount);
                Assert.Null(vm.SelectedSummaryIssue);
                explanationColumn.SetFilter([explanation]);
                Layout(window);
                Assert.Equal(explanation, Assert.Single(SummaryCell(row, 6).GetVisualDescendants().OfType<TextBlock>()).Text);
                table.ClearAllFilters();
                Assert.Equal(6, table.FilteredItemCount);

                // Switch segments via the custom SegmentedControl between Summary and Details.
                picker.SelectedIndex = 1;
                Layout(window);
                Assert.Equal(XptValidationViewMode.Details, vm.SelectedViewMode);
                Assert.False(table.IsEffectivelyVisible);
                Assert.True(findingsTable.IsEffectivelyVisible);
                Assert.Equal(7, findingsTable.SourceItemCount);
                picker.SelectedIndex = 0;
                Layout(window);
                Assert.True(table.IsEffectivelyVisible);
                Assert.False(findingsTable.IsEffectivelyVisible);

                await AssertNavigationAsync(navigation.RequestNavigateAsync(region, "Other"));
                await AssertNavigationAsync(navigation.RequestNavigateAsync(region, entry.Key!));
                Layout(window);
                view = Assert.Single(host.GetVisualDescendants().OfType<XptValidationView>());
                vm = Assert.IsType<XptValidationViewModel>(view.DataContext);
                Assert.Equal(explanation, Assert.Single(vm.SummaryRows, item => item.Found == 2).SavedExplanation);

                table = view.FindControl<RecordTable>("IssuesTable")!;
                Assert.IsType<TableViewColumn>(table.Columns[6]).SetFilter([explanation]);
                Assert.Equal(1, table.FilteredItemCount);
                type = view.FindControl<AtomComboBox>("ValidationDataType")!;
                type.SelectedIndex = 1;
                await WaitForSummaryStateAsync(vm, () => vm.SummaryRows.Count == 6);
                Assert.Equal(0, table.ActiveFilterCount);
                Assert.Equal(6, table.FilteredItemCount);
                Assert.All(vm.SummaryRows, item => Assert.Empty(item.SavedExplanation));
                Assert.Equal(CdiscDataType.Sdtm, projects.CdiscDataType);
                type.SelectedIndex = 0;
                await WaitForSummaryStateAsync(vm, () => vm.SummaryRows.Count == 6);
                Assert.Equal(explanation, Assert.Single(vm.SummaryRows, item => item.Found == 2).SavedExplanation);
                projects.CurrentProject = new Project { Id = 2 };
                await WaitForSummaryStateAsync(vm, () => vm.StatusText == UiText.Get(UiTextKey.XptValidationNoFindings));
                Assert.Empty(vm.SummaryRows);
                Assert.Null(vm.SelectedSummaryIssue);
                Assert.NotNull(vm.ConfigurationText);
                type.SelectedIndex = 1;
                var ready = string.Format(UiText.Get(UiTextKey.XptValidationReady), "ADaM");
                await WaitForSummaryStateAsync(vm, () => vm.StatusText == ready);
                Assert.Empty(vm.SummaryRows);
                Assert.Null(vm.ConfigurationText);
                await AssertNavigationAsync(navigation.RequestNavigateAsync(region, "Other"));

                TableViewCell SummaryCell(XptValidationSummaryRow issueRow, int index)
                {
                    var container = Assert.Single(table.GetVisualDescendants().OfType<TableViewRow>(),
                        item => ReferenceEquals(item.DataContext, issueRow));
                    return Assert.Single(container.GetVisualDescendants().OfType<TableViewCell>(), cell => cell.Column == table.Columns[index]);
                }
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);

    [Fact]
    public async Task ValidationSummaryExplanationsMigratePersistAndCannotAttachToANewerRun()
    {
        var first = RowFinding("ts.xpt", 1);
        var second = first with { Message = "Other message" };
        var oldSnapshot = new XptValidationSnapshot(Run(first, second), DateTimeOffset.UtcNow);
        using var database = new ValidationDatabase(oldSnapshot);
        var store = database.OpenStore();
        var legacy = Assert.IsType<XptValidationSummary>(await store.LoadSummaryAsync(1, CdiscDataType.Sdtm, default));
        Assert.Equal(oldSnapshot.CompletedAt, legacy.CompletedAt);
        Assert.Equal(2, legacy.Issues.Count);
        Assert.All(legacy.Issues, issue => Assert.Empty(issue.Explanation));
        var firstKey = XptValidationIssueKey.From(first);
        var secondKey = XptValidationIssueKey.From(second);
        Assert.True(await store.TrySaveExplanationAsync(1, CdiscDataType.Sdtm, legacy.Revision, firstKey, "first", default));
        Assert.True(await database.OpenStore().TrySaveExplanationAsync(1, CdiscDataType.Sdtm, legacy.Revision, secondKey, "第二项", default));
        var reopenedStore = database.OpenStore();
        Assert.Equal("first", await FirstExplanationAsync());
        Assert.True(await reopenedStore.TrySaveExplanationAsync(1, CdiscDataType.Sdtm, legacy.Revision, firstKey, " \n", default));
        Assert.Empty(await FirstExplanationAsync());
        var retained = Assert.IsType<XptValidationSummary>(await reopenedStore.LoadSummaryAsync(1, CdiscDataType.Sdtm, default));
        Assert.Equal("第二项", Assert.Single(retained.Issues, issue => issue.Key == secondKey).Explanation);
        var diagnostics = Assert.IsType<XptValidationSnapshot>(await reopenedStore.LoadAsync(1, CdiscDataType.Sdtm, default));
        Assert.Equal(first.Record, diagnostics.Run.Findings[0].Record);
        Assert.Equal(oldSnapshot.CompletedAt, diagnostics.CompletedAt);

        // Even an identical timestamp and diagnosis payload do not make two runs the same.
        await reopenedStore.SaveAsync(1, CdiscDataType.Sdtm, oldSnapshot, default);
        Assert.False(await store.TrySaveExplanationAsync(1, CdiscDataType.Sdtm, legacy.Revision, firstKey, "stale", default));
        var replacement = Assert.IsType<XptValidationSummary>(await store.LoadSummaryAsync(1, CdiscDataType.Sdtm, default));
        Assert.NotEqual(legacy.Revision, replacement.Revision);
        Assert.All(replacement.Issues, issue => Assert.Empty(issue.Explanation));
        database.Execute("DELETE FROM [Project] WHERE [Id] = 1;");
        Assert.Null(await store.LoadSummaryAsync(1, CdiscDataType.Sdtm, default));
        Assert.False(await store.TrySaveExplanationAsync(1, CdiscDataType.Sdtm, replacement.Revision, firstKey, "deleted", default));

        async Task<string> FirstExplanationAsync() => Assert.Single((await reopenedStore.LoadSummaryAsync(1, CdiscDataType.Sdtm, default))!
            .Issues, issue => issue.Key == firstKey).Explanation;
    }

    [Fact]
    public async Task ValidationSummaryResolvesVariableMagicTokensAndMigratesLegacyExplanations()
    {
        var mbTestCd1 = new XptValidationFinding(false, "mb.xpt", "CT2002", DiagnosticType.Error,
            "%Variable% value not found in 'Microbiology Test Code' extensible codelist", null, ["MBTESTCD"],
            [new("MBTESTCD", "CUSTOM1")], new XptPhysicalRecord(ObjectId.NewObjectId(), 1));
        var mbTestCd2 = mbTestCd1 with { Record = new XptPhysicalRecord(ObjectId.NewObjectId(), 2) };
        var mbTest = new XptValidationFinding(false, "mb.xpt", "CT2002", DiagnosticType.Error,
            "%Variable% value not found in 'Microbiology Test Name' extensible codelist", null, ["MBTEST"],
            [new("MBTEST", "Custom Test")], new XptPhysicalRecord(ObjectId.NewObjectId(), 1));
        var cmStart = new XptValidationFinding(false, "cm.xpt", "SD0002", DiagnosticType.Error,
            "Null value in %Variable% variable marked as Required", null, ["CMSTDTC"],
            [new("CMSTDTC", null)], new XptPhysicalRecord(ObjectId.NewObjectId(), 3));
        var cmEnd = new XptValidationFinding(false, "cm.xpt", "SD0002", DiagnosticType.Error,
            "Null value in %Variable% variable marked as Required", null, ["CMENDTC"],
            [new("CMENDTC", null)], new XptPhysicalRecord(ObjectId.NewObjectId(), 4));
        var missingEpoch = new XptValidationFinding(false, "MB", "SD1077", DiagnosticType.Warning,
            "Regulatory Expected variable %Variable% not found", null, [],
            [new("VARIABLE", "EPOCH")], null);

        var snapshot = new XptValidationSnapshot(Run(mbTestCd1, mbTestCd2, mbTest, cmStart, cmEnd, missingEpoch), DateTimeOffset.UtcNow);
        using var database = new ValidationDatabase(snapshot);
        var store = database.OpenStore();
        var initial = Assert.IsType<XptValidationSummary>(await store.LoadSummaryAsync(1, CdiscDataType.Sdtm, default));

        Assert.Equal(5, initial.Issues.Count);
        Assert.All(initial.Issues, issue => Assert.DoesNotContain("%Variable%", issue.Key.Message, StringComparison.Ordinal));
        var mbTestCdIssue = Assert.Single(initial.Issues, issue =>
            issue.Key.Message == "MBTESTCD value not found in 'Microbiology Test Code' extensible codelist");
        Assert.Equal(2, mbTestCdIssue.Found);
        Assert.Single(initial.Issues, issue =>
            issue.Key.Message == "MBTEST value not found in 'Microbiology Test Name' extensible codelist" && issue.Found == 1);
        Assert.Single(initial.Issues, issue =>
            issue.Key.Message == "Null value in CMSTDTC variable marked as Required" && issue.Found == 1);
        Assert.Single(initial.Issues, issue =>
            issue.Key.Message == "Null value in CMENDTC variable marked as Required" && issue.Found == 1);
        Assert.Single(initial.Issues, issue =>
            issue.Key.Message == "Regulatory Expected variable EPOCH not found" && issue.Found == 1);

        // Simulate a legacy explanation previously persisted under the unexpanded %Variable% key.
        var rawMbTestCdKey = XptValidationIssueKey.RawFrom(mbTestCd1);
        Assert.True(await store.TrySaveExplanationAsync(1, CdiscDataType.Sdtm, initial.Revision, rawMbTestCdKey, "Sponsor custom microbiology test", default));
        var loadedWithLegacy = Assert.IsType<XptValidationSummary>(await store.LoadSummaryAsync(1, CdiscDataType.Sdtm, default));
        Assert.Equal("Sponsor custom microbiology test",
            Assert.Single(loadedWithLegacy.Issues, issue => issue.Key == mbTestCdIssue.Key).Explanation);

        // Clearing the explanation via the resolved key must also clear the legacy %Variable% entry.
        Assert.True(await store.TrySaveExplanationAsync(1, CdiscDataType.Sdtm, loadedWithLegacy.Revision, mbTestCdIssue.Key, string.Empty, default));
        var cleared = Assert.IsType<XptValidationSummary>(await store.LoadSummaryAsync(1, CdiscDataType.Sdtm, default));
        Assert.Empty(Assert.Single(cleared.Issues, issue => issue.Key == mbTestCdIssue.Key).Explanation);
    }

    private static async Task AssertNavigationAsync(Task<NavigationResult> task)
    {
        var result = await task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(result.IsFailed, result.Exception?.ToString());
    }

    private static async Task WaitForSummaryStateAsync(XptValidationViewModel vm, Func<bool> ready)
    {
        if (ready())
            return;
        var completion = new TaskCompletionSource<bool>();
        System.ComponentModel.PropertyChangedEventHandler changed = (_, _) =>
        {
            if (ready())
                completion.TrySetResult(true);
        };
        vm.PropertyChanged += changed;
        try
        {
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            vm.PropertyChanged -= changed;
        }
    }

    [Theory]
    [InlineData(CdiscDataType.Sdtm, "SDTM", "SDTM-IG 3.4", "SDTM-IG 3.2")]
    [InlineData(CdiscDataType.Adam, "ADaM", "ADaM-IG 1.3", "ADaM-IG 1.2")]
    public Task ValidationSavesProjectSettingsBeforeStartingFromTheAtomDialog(CdiscDataType type, string label, string ig, string olderIg) =>
        headless.Session.Dispatch(async () =>
        {
            const string nmpa = "NMPA (2508.1)";
            const string marchCt = "2026-03-27";
            var project = new Project { Id = 1, ProjectCode = "SYNTHETIC", ProtocolCode = "TEST-PROTOCOL" };
            var projects = new CurrentProjectService { CurrentProject = project, CdiscDataType = type };
            using var database = new ValidationDatabase();
            using var sql = database.OpenProjectScope();
            var configs = new ProjectConfigService(sql);
            if (type == CdiscDataType.Sdtm)
                await configs.SaveAsync(new ProjectConfigDto { ProjectId = project.Id, SdtmIgVersion = SdtmIgVersion.SDTMIG3_3,
                    AdamIgVersion = AdamIgVersion.ADAMIG1_1, Language = Language.Zh });
            var original = await configs.GetByProjectIdAsync(project.Id);
            Assert.Equal(type == CdiscDataType.Adam, original.Id == 0);
            var other = await configs.SaveAsync(new ProjectConfigDto { ProjectId = 2, DataStandardVersion = "ADaM-IG 1.1 (FDA)" });
            ProjectConfig? atStart = null;
            var service = new ControlledValidationService
            {
                OnStart = id => atStart = sql.GetConnectionScope("project").Queryable<ProjectConfig>().First(row => row.ProjectId == id)
            };
            var store = new MemoryValidationStore();
            var previous = new XptValidationSnapshot(Run(RowFinding("prior.xpt", 1)), DateTimeOffset.UtcNow.AddDays(-1));
            await store.SaveAsync(project.Id, type, previous, default);
            var window = CreateOverlayWindow();
            using var registrations = CreateValidationDialogServices();
            var vm = new XptValidationViewModel(projects, service, store, new DialogHostService(registrations, () => window), configs);
            var view = new XptValidationView { DataContext = vm };
            window.Content = view;
            await vm.OnNavigatedToAsync(null!);
            try
            {
                window.Show();
                Layout(window);
                var start = Assert.Single(view.GetLogicalDescendants().OfType<AtomButton>(), b => b.Command == vm.ValidateCommand);
                var dialog = await OpenSetupAsync();
                var engine = dialog.FindControl<AtomComboBox>("ValidationEnginePicker")!;
                Assert.Equal("FDA (2508.1)", engine.SelectedItem);
                engine.SelectedIndex = 1;
                dialog.FindControl<AtomComboBox>("SdtmCtPicker")!.SelectedIndex = 1;
                AssertUnchanged(await configs.GetByProjectIdAsync(project.Id));
                Click(window, dialog.FindControl<AtomButton>("CancelValidationSetup")!);
                await vm.ValidateCommand.ExecutionTask!.WaitAsync(TimeSpan.FromSeconds(5));
                Layout(window);
                Assert.Empty(service.Runs);
                AssertUnchanged(await configs.GetByProjectIdAsync(project.Id));
                Assert.Same(previous, await store.LoadAsync(project.Id, type, default));
                Assert.Empty(window.GetVisualDescendants().OfType<AtomDialog>());
                Assert.True(start.IsEffectivelyEnabled);

                dialog = await OpenSetupAsync();
                var tags = dialog.GetVisualDescendants().OfType<AtomTag>().Where(tag => tag.IsEffectivelyVisible);
                Assert.Contains(tags, tag => tag.Text == project.ProjectCode);
                Assert.Contains(tags, tag => tag.Text == label);
                Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == project.ProtocolCode);
                var hints = dialog.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToArray();
                Assert.Contains(UiText.Get(UiTextKey.XptValidationSaveToProjectConfig), hints);
                Assert.Equal(type == CdiscDataType.Adam, hints.Contains(UiText.Get(UiTextKey.XptValidationLatestAdamCt)));
                engine = dialog.FindControl<AtomComboBox>("ValidationEnginePicker")!;
                var guide = dialog.FindControl<AtomComboBox>("DataStandardPicker")!;
                var ct = dialog.FindControl<AtomComboBox>("SdtmCtPicker")!;
                var includeCustomRules = dialog.FindControl<AtomCheckBox>("IncludeCustomRulesCheckBox")!;
                Assert.True(includeCustomRules.IsEffectivelyVisible);
                Assert.True(includeCustomRules.IsChecked);
                Assert.Equal("FDA (2508.1)", engine.SelectedItem);
                Assert.Equal($"{ig} (FDA)", guide.SelectedItem);
                Assert.Equal("2026-09-25", ct.SelectedItem);
                engine.SelectedIndex = 1;
                Layout(window);
                Assert.Equal(new[] { $"{ig} (NMPA)", $"{olderIg} (NMPA)" }, guide.ItemsSource!.Cast<string>());
                Assert.Equal($"{ig} (NMPA)", guide.SelectedItem);
                guide.SelectedIndex = 1;
                ct.SelectedIndex = 1;
                var confirm = dialog.FindControl<AtomButton>("ConfirmValidationSetup")!;
                Assert.True(confirm.IsEffectivelyEnabled);
                Click(window, confirm);
                await WaitForUiAsync(window, () => service.Runs.Count == 1);
                var request = Assert.Single(service.Runs);
                Assert.Same(project, request.Project);
                Assert.Equal(type, request.Type);
                Assert.Equal(new XptValidationConfig(nmpa, $"{olderIg} (NMPA)", marchCt), request.Config);
                var committed = Assert.IsType<ProjectConfig>(atStart);
                Assert.True(committed.Id > 0);
                if (original.Id > 0)
                    Assert.Equal(original.Id, committed.Id);
                Assert.Equal(original.ProjectId, committed.ProjectId);
                Assert.Equal((original.SdtmIgVersion, original.AdamIgVersion, original.Language),
                    (committed.SdtmIgVersion, committed.AdamIgVersion, committed.Language));
                Assert.Equal((request.Config.Engine, request.Config.DataStandard, request.Config.SdtmCtVersion),
                    (committed.ValidationEngine, committed.DataStandardVersion, committed.SdtmCtVersion));
                using var reopenedSql = database.OpenProjectScope();
                var reopened = new ProjectConfigService(reopenedSql);
                var persisted = await reopened.GetDtoByProjectIdAsync(project.Id);
                Assert.Equal((committed.Id, request.Config.Engine, request.Config.DataStandard, request.Config.SdtmCtVersion),
                    (persisted.Id, persisted.ValidationEngine, persisted.DataStandardVersion, persisted.SdtmCtVersion));
                var untouched = await reopened.GetDtoByProjectIdAsync(other.ProjectId);
                Assert.Equal((other.Id, other.DataStandardVersion, other.ValidationEngine, other.SdtmCtVersion),
                    (untouched.Id, untouched.DataStandardVersion, untouched.ValidationEngine, untouched.SdtmCtVersion));
                Assert.True(vm.IsRunning);
                Assert.Empty(window.GetVisualDescendants().OfType<AtomDialog>());
                Assert.Same(previous, vm.Snapshot);
                var result = new XptValidationRun(request.Config.Engine, request.Config.DataStandard, "Define-XML 2.1 (NMPA)",
                    request.Config.SdtmCtVersion, type == CdiscDataType.Adam ? "2026-09-25" : null, []);
                request.Completion.SetResult(result);
                await vm.ValidateCommand.ExecutionTask!.WaitAsync(TimeSpan.FromSeconds(5));
                Layout(window);
                Assert.Same(result, vm.Run);
                Assert.Same(result, (await store.LoadAsync(project.Id, type, default))!.Run);
                var configuration = Assert.IsType<string>(vm.ConfigurationText);
                Assert.Contains(request.Config.Engine, configuration);
                Assert.Contains(request.Config.DataStandard, configuration);
                Assert.Contains(request.Config.SdtmCtVersion, configuration);
                Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == configuration);
                Assert.True(start.IsEffectivelyEnabled);

                void AssertUnchanged(ProjectConfig config)
                {
                    Assert.Equal((original.Id, original.ValidationEngine, original.DataStandardVersion, original.SdtmCtVersion),
                        (config.Id, config.ValidationEngine, config.DataStandardVersion, config.SdtmCtVersion));
                }

                async Task<DefineValidationConfigDialog> OpenSetupAsync()
                {
                    Click(window, start);
                    var shell = await WaitForOpenSetupAsync(window);
                    Assert.True(shell.IsModal);
                    Assert.Equal(UiText.Get(UiTextKey.XptValidationConfirmConfig), shell.Title);
                    Assert.Empty(service.Runs);
                    Assert.False(vm.IsRunning);
                    Assert.False(start.IsEffectivelyEnabled);
                    Assert.Same(previous, vm.Snapshot);
                    return Assert.Single(window.GetVisualDescendants().OfType<DefineValidationConfigDialog>());
                }
            }
            finally
            {
                await vm.OnUnloadAsync(default);
                window.Close();
            }
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task ValidationSetupAllowsDisablingCustomRulesAndHidesOptionOutsideXptValidation() =>
        headless.Session.Dispatch(async () =>
        {
            var project = new Project { Id = 1, ProjectCode = "SYNTHETIC", ProtocolCode = "TEST-PROTOCOL" };
            var projects = new CurrentProjectService { CurrentProject = project, CdiscDataType = CdiscDataType.Sdtm };
            using var database = new ValidationDatabase();
            using var sql = database.OpenProjectScope();
            var configs = new ProjectConfigService(sql);
            var service = new ControlledValidationService();
            var store = new MemoryValidationStore();
            var window = CreateOverlayWindow();
            using var registrations = CreateValidationDialogServices();
            var dialogs = new DialogHostService(registrations, () => window);
            var vm = new XptValidationViewModel(projects, service, store, dialogs, configs);
            var view = new XptValidationView { DataContext = vm };
            window.Content = view;
            await vm.OnNavigatedToAsync(null!);
            try
            {
                window.Show();
                Layout(window);
                var start = Assert.Single(view.GetLogicalDescendants().OfType<AtomButton>(), b => b.Command == vm.ValidateCommand);
                Click(window, start);
                await WaitForOpenSetupAsync(window);
                var dialog = Assert.Single(window.GetVisualDescendants().OfType<DefineValidationConfigDialog>());
                var checkBox = dialog.FindControl<AtomCheckBox>("IncludeCustomRulesCheckBox")!;
                Assert.True(checkBox.IsEffectivelyVisible);
                Assert.True(checkBox.IsChecked);

                checkBox.IsChecked = false;
                Layout(window);
                Click(window, dialog.FindControl<AtomButton>("ConfirmValidationSetup")!);
                await WaitForUiAsync(window, () => service.Runs.Count == 1);
                var request = Assert.Single(service.Runs);
                Assert.False(request.Config.IncludeCustomRules);
                request.Completion.SetResult(new XptValidationRun(request.Config.Engine, request.Config.DataStandard,
                    "Define-XML 2.1 (FDA)", request.Config.SdtmCtVersion, null, []));
                await vm.ValidateCommand.ExecutionTask!.WaitAsync(TimeSpan.FromSeconds(5));
                Layout(window);

                // In Define-only validation mode, the XPT custom rules option stays hidden.
                var defineDialogVm = new DefineValidationConfigViewModel();
                var defineDialog = new DefineValidationConfigDialog { DataContext = defineDialogVm };
                await defineDialogVm.OnDialogOpenedAsync(new DialogParameters
                {
                    { "ProjectCode", project.ProjectCode },
                    { "ProtocolCode", project.ProtocolCode },
                    {
                        "Config", new ProjectConfigDto
                        {
                            ProjectId = project.Id,
                            ValidationEngine = "FDA (2508.1)",
                            DataStandardVersion = "SDTM-IG 3.4 (FDA)",
                            SdtmCtVersion = "2026-09-25"
                        }
                    }
                }, default);
                window.Content = defineDialog;
                Layout(window);
                var hiddenCheckBox = defineDialog.FindControl<AtomCheckBox>("IncludeCustomRulesCheckBox")!;
                Assert.False(hiddenCheckBox.IsEffectivelyVisible);
            }
            finally
            {
                await vm.OnUnloadAsync(default);
                window.Close();
            }
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task CustomValidationRulesDialogCreatesSavesTogglesAndClosesFromUi() =>
        headless.Session.Dispatch(async () =>
        {
            var tempRulesPath = Path.Combine(Path.GetTempPath(), $"patches-ui-rules-{Guid.NewGuid():N}.json");
            var ruleStore = new CustomXptRuleStore(tempRulesPath);
            var project = new Project { Id = 1, ProjectCode = "SYNTHETIC", ProtocolCode = "TEST-PROTOCOL" };
            var projects = new CurrentProjectService { CurrentProject = project, CdiscDataType = CdiscDataType.Sdtm };
            using var database = new ValidationDatabase();
            using var sql = database.OpenProjectScope();
            var configs = new ProjectConfigService(sql);
            var service = new ControlledValidationService();
            var store = new MemoryValidationStore();
            var window = CreateOverlayWindow();
            using var registrations = CreateValidationDialogServices();
            var dialogs = new DialogHostService(registrations, () => window);
            var messages = new RecordingMessageService();
            var vm = new XptValidationViewModel(projects, service, store, dialogs, configs, messageService: messages, customRuleStore: ruleStore);
            var view = new XptValidationView { DataContext = vm };
            window.Content = view;
            await vm.OnNavigatedToAsync(null!);
            try
            {
                window.Show();
                Layout(window);
                var manageButton = view.FindControl<AtomButton>("ManageCustomRulesButton")!;
                Assert.True(manageButton.IsEffectivelyVisible);
                Click(window, manageButton);
                await WaitForOpenSetupAsync(window);
                var dialog = Assert.Single(window.GetVisualDescendants().OfType<CustomValidationRulesDialog>());
                var dialogVm = Assert.IsType<CustomValidationRulesViewModel>(dialog.DataContext);

                Assert.Equal(3, dialogVm.FilteredRules.Count);
                Assert.False(dialogVm.CanDeleteSelectedRule);
                var rulesList = dialog.FindControl<ItemsControl>("RulesList")!;
                var renderedTexts = rulesList.GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Where(t => t.IsEffectivelyVisible)
                    .Select(t => t.Text)
                    .ToArray();
                Assert.Contains("KT0001", renderedTexts);
                Assert.Contains("KT0002", renderedTexts);
                Assert.Contains("KT0003", renderedTexts);

                // Create a new rule KT0004 via button click
                Click(window, dialog.FindControl<AtomButton>("AddRuleButton")!);
                Layout(window);
                Assert.Equal("KT0004", dialogVm.DraftId);
                Assert.True(dialogVm.CanDeleteSelectedRule);

                // Configure by selecting check kind + clicking variable chip + entering allowed values
                dialogVm.DraftCheckKind = dialogVm.CheckKindOptions.First(o => Equals(o.Value, CustomXptRuleCheckKind.AllowedValues));
                dialogVm.ApplyVariableChipCommand.Execute("AESEV");
                dialogVm.DraftAllowedValues = "MILD, MODERATE, SEVERE";
                Layout(window);
                Assert.Contains("AESEV", dialogVm.RulePreviewSummary);

                // Duplicate ID triggers Warning toast and blocks save
                dialogVm.DraftId = "KT0002";
                Click(window, dialog.FindControl<AtomButton>("SaveRuleButton")!);
                Layout(window);
                Assert.Contains(messages.Messages, m => m.Kind == "Warning" && m.Text.Contains("KT0002"));

                // Restore unique ID, save rule and verify Success toast + JSON persistence
                dialogVm.DraftId = "KT0004";
                Click(window, dialog.FindControl<AtomButton>("SaveRuleButton")!);
                Layout(window);
                Assert.Contains(messages.Messages, m => m.Kind == "Success" && m.Text.Contains("KT0004"));
                var persisted = new CustomXptRuleStore(tempRulesPath).GetRules();
                Assert.Equal(4, persisted.Count);
                Assert.Contains(persisted, r => r.Id == "KT0004" && r.VariablePattern == "AESEV" && r.CheckKind == CustomXptRuleCheckKind.AllowedValues);

                // Create a Phase 2 CrossDatasetLookup rule (KT0005) via chips and save
                Click(window, dialog.FindControl<AtomButton>("AddRuleButton")!);
                Layout(window);
                Assert.Equal("KT0005", dialogVm.DraftId);
                dialogVm.DraftCheckKind = dialogVm.CheckKindOptions.First(o => Equals(o.Value, CustomXptRuleCheckKind.CrossDatasetLookup));
                dialogVm.ApplyVariableChipCommand.Execute("USUBJID");
                dialogVm.SelectReferenceDatasetChipCommand.Execute("DM");
                Layout(window);
                Assert.True(dialogVm.IsCrossDatasetLookupCheck);
                Assert.Contains("DM", dialogVm.RulePreviewSummary);
                Click(window, dialog.FindControl<AtomButton>("SaveRuleButton")!);
                Layout(window);
                Assert.Contains(messages.Messages, m => m.Kind == "Success" && m.Text.Contains("KT0005"));

                // Create a Phase 2 GroupConsistency rule (KT0006) via chips and save
                Click(window, dialog.FindControl<AtomButton>("AddRuleButton")!);
                Layout(window);
                Assert.Equal("KT0006", dialogVm.DraftId);
                dialogVm.DraftCheckKind = dialogVm.CheckKindOptions.First(o => Equals(o.Value, CustomXptRuleCheckKind.GroupConsistency));
                dialogVm.ApplyVariableChipCommand.Execute("--TEST");
                dialogVm.ApplyGroupByChipCommand.Execute("--TESTCD");
                Layout(window);
                Assert.True(dialogVm.IsGroupConsistencyCheck);
                Assert.Contains("--TESTCD", dialogVm.RulePreviewSummary);
                Click(window, dialog.FindControl<AtomButton>("SaveRuleButton")!);
                Layout(window);
                Assert.Contains(messages.Messages, m => m.Kind == "Success" && m.Text.Contains("KT0006"));

                var persistedPhase2 = new CustomXptRuleStore(tempRulesPath).GetRules();
                Assert.Equal(6, persistedPhase2.Count);
                Assert.Contains(persistedPhase2, r => r.Id == "KT0005" && r.CheckKind == CustomXptRuleCheckKind.CrossDatasetLookup && r.ReferenceDataset == "DM");
                Assert.Contains(persistedPhase2, r => r.Id == "KT0006" && r.CheckKind == CustomXptRuleCheckKind.GroupConsistency && r.GroupByVariables == "--TESTCD");

                // Close dialog
                Click(window, dialog.FindControl<AtomButton>("CloseCustomRulesDialog")!);
                await WaitForUiAsync(window, () => !window.GetVisualDescendants().OfType<CustomValidationRulesDialog>().Any());
            }
            finally
            {
                await vm.OnUnloadAsync(default);
                window.Close();
                if (File.Exists(tempRulesPath))
                    File.Delete(tempRulesPath);
            }
            return true;
        }, CancellationToken.None);

    [Theory]
    [InlineData("close")]
    [InlineData("project")]
    [InlineData("page type")]
    [InlineData("project type")]
    [InlineData("departure")]
    public Task ValidationSetupClosesWithoutStartingForACancelledContext(string change) =>
        headless.Session.Dispatch(async () =>
        {
            var projects = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
            var service = new ControlledValidationService();
            var store = new MemoryValidationStore();
            var saved = new XptValidationSnapshot(Run(), DateTimeOffset.UtcNow);
            await store.SaveAsync(1, CdiscDataType.Sdtm, saved, default);
            var window = CreateOverlayWindow();
            using var registrations = CreateValidationDialogServices();
            using var database = new ValidationDatabase();
            using var sql = database.OpenProjectScope();
            var configs = new ProjectConfigService(sql);
            var vm = new XptValidationViewModel(projects, service, store, new DialogHostService(registrations, () => window), configs);
            window.Content = new XptValidationView { DataContext = vm };
            await vm.OnNavigatedToAsync(null!);
            try
            {
                window.Show();
                Layout(window);
                var pending = vm.ValidateCommand.ExecuteAsync(null);
                await WaitForOpenSetupAsync(window);
                var dialog = Assert.Single(window.GetVisualDescendants().OfType<DefineValidationConfigDialog>());
                dialog.FindControl<AtomComboBox>("ValidationEnginePicker")!.SelectedIndex = 1;
                var setup = Assert.Single(service.Setups);
                switch (change)
                {
                    case "close":
                        Click(window, Assert.Single(window.GetVisualDescendants().OfType<Button>(),
                            button => button.Name == "PART_CloseButton" && button.IsEffectivelyVisible));
                        break;
                    case "project": projects.CurrentProject = new Project { Id = 2 }; break;
                    case "page type": vm.SelectedDataType = vm.DataTypes[1]; break;
                    case "project type": projects.CdiscDataType = CdiscDataType.Adam; break;
                    case "departure": await vm.OnNavigatedFromAsync(null!); break;
                }
                await pending.WaitAsync(TimeSpan.FromSeconds(5));
                Layout(window);
                Assert.Empty(window.GetVisualDescendants().OfType<AtomDialog>());
                Assert.Equal(change != "close", setup.Token.IsCancellationRequested);
                Assert.Empty(service.Runs);
                Assert.False(vm.IsRunning);
                Assert.Equal(change != "departure", vm.ValidateCommand.CanExecute(null));
                Assert.Same(saved, await store.LoadAsync(1, CdiscDataType.Sdtm, default));
                Assert.Equal(0, sql.GetConnectionScope("project").Queryable<ProjectConfig>().Count());
            }
            finally
            {
                await vm.OnUnloadAsync(default);
                window.Close();
            }
            return true;
        }, CancellationToken.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LateSetupOrConfirmationCannotStartValidationInANewerContext(bool alreadyOpened) =>
        headless.Session.Dispatch(async () =>
        {
            var projects = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
            var setup = await new ControlledValidationService().GetSetupAsync(projects.CurrentProject!, CdiscDataType.Sdtm, default);
            var deferredSetup = new TaskCompletionSource<XptValidationSetup>();
            var service = new ControlledValidationService { LoadSetup = (_, _, _) => alreadyOpened ? Task.FromResult(setup) : deferredSetup.Task };
            var dialogs = new DeferredValidationDialog();
            using var database = new ValidationDatabase();
            using var sql = database.OpenProjectScope();
            var vm = new XptValidationViewModel(projects, service, new MemoryValidationStore(), dialogs, new ProjectConfigService(sql));
            await vm.OnNavigatedToAsync(null!);
            try
            {
                var pending = vm.ValidateCommand.ExecuteAsync(null);
                Assert.Equal(alreadyOpened ? 1 : 0, dialogs.Shown);
                projects.CurrentProject = new Project { Id = 2 };
                Assert.True(Assert.Single(service.Setups).Token.IsCancellationRequested);
                deferredSetup.SetResult(setup);
                dialogs.Completion.SetResult(new DialogHostResult { Result = DialogButtonResult.OK,
                    Parameters = new DialogParameters { { "Config", setup.SuggestedConfig } } });
                await pending.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(alreadyOpened ? 1 : 0, dialogs.Shown);
                Assert.Empty(service.Runs);
                Assert.Equal(0, sql.GetConnectionScope("project").Queryable<ProjectConfig>().Count());
                Assert.Null(vm.Snapshot);
                Assert.True(vm.ValidateCommand.CanExecute(null));
            }
            finally
            {
                await vm.OnUnloadAsync(default);
            }
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task AProjectSettingsWriteFailurePreventsValidationAndKeepsThePreviousResult() =>
        headless.Session.Dispatch(async () =>
        {
            using var database = new ValidationDatabase();
            using var sql = database.OpenProjectScope();
            var configs = new ProjectConfigService(sql);
            var original = await configs.SaveAsync(new ProjectConfigDto { ProjectId = 1, SdtmCtVersion = "2026-03-27" });
            database.Execute("""
                CREATE TRIGGER RejectValidationSettings BEFORE UPDATE ON [ProjectConfig]
                BEGIN SELECT RAISE(ABORT, 'Test project configuration write rejected'); END;
                """);
            var projects = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
            var validator = new ControlledValidationService();
            var store = new MemoryValidationStore();
            var previous = new XptValidationSnapshot(Run(RowFinding("previous.xpt", 1)), DateTimeOffset.UtcNow);
            await store.SaveAsync(1, CdiscDataType.Sdtm, previous, default);
            var vm = new XptValidationViewModel(projects, validator, store, ConfirmedValidationDialog.Instance, configs);
            await vm.OnNavigatedToAsync(null!);
            try
            {
                await vm.ValidateCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Empty(validator.Runs);
                Assert.False(vm.IsRunning);
                Assert.True(vm.ValidateCommand.CanExecute(null));
                Assert.Same(previous, vm.Snapshot);
                Assert.Same(previous, await store.LoadAsync(1, CdiscDataType.Sdtm, default));
                Assert.Contains(UiText.Get(UiTextKey.XptValidationSaveConfigFailed).Split("{0}")[0], vm.StatusText);
                Assert.Contains("Test project configuration write rejected", vm.StatusText);
                Assert.EndsWith(UiText.Get(UiTextKey.XptValidationShowingSaved), vm.StatusText);
                Assert.Equal(original.SdtmCtVersion, (await configs.GetDtoByProjectIdAsync(1)).SdtmCtVersion);
            }
            finally
            {
                await vm.OnUnloadAsync(default);
            }
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task StandaloneDefineDialogStillReturnsAnIndependentProjectConfigDto() =>
        headless.Session.Dispatch(async () =>
        {
            using var registrations = CreateValidationDialogServices();
            var window = CreateOverlayWindow();
            var host = new DialogHostService(registrations, () => window);
            var original = new ProjectConfigDto { ProjectId = 1, DataStandardVersion = "SDTM-IG 3.2 (FDA)" };
            try
            {
                window.Show();
                Layout(window);
                var pending = host.ShowDialogAsync(DefineValidationConfigViewModel.DialogName, new DialogParameters { { "Config", original } });
                await WaitForOpenSetupAsync(window);
                var dialog = Assert.Single(window.GetVisualDescendants().OfType<DefineValidationConfigDialog>());
                var model = Assert.IsType<DefineValidationConfigViewModel>(dialog.DataContext);
                Assert.False(model.IsXptValidation);
                var guide = dialog.FindControl<AtomComboBox>("DataStandardPicker")!;
                Assert.Equal(original.DataStandardVersion, guide.SelectedItem);
                guide.SelectedItem = "SDTM-IG 3.4 (FDA)";
                Click(window, dialog.FindControl<AtomButton>("ConfirmValidationSetup")!);
                var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(DialogButtonResult.OK, result.Result);
                var confirmed = result.Parameters!.GetValue<ProjectConfigDto>("Config");
                Assert.NotSame(original, confirmed);
                Assert.Equal(original.ProjectId, confirmed.ProjectId);
                Assert.Equal("SDTM-IG 3.4 (FDA)", confirmed.DataStandardVersion);
                Assert.Equal("SDTM-IG 3.2 (FDA)", original.DataStandardVersion);
            }
            finally
            {
                window.Close();
            }
            return true;
        }, CancellationToken.None);

    private static ServiceProvider CreateValidationDialogServices() => new ServiceCollection()
        .AddKeyedTransient<Control>(DefineValidationConfigViewModel.DialogName,
            (_, _) => new DefineValidationConfigDialog { DataContext = new DefineValidationConfigViewModel() })
        .AddKeyedTransient<Control>(CustomValidationRulesViewModel.DialogName,
            (_, _) => new CustomValidationRulesDialog { DataContext = new CustomValidationRulesViewModel() })
        .BuildServiceProvider();

    private static Window CreateOverlayWindow() => new()
    {
        Width = 1050, Height = 700,
        Template = new FuncControlTemplate<Window>((owner, scope) =>
        {
            var presenter = new ContentPresenter { Name = "PART_ContentPresenter", Content = owner.Content };
            var layers = new VisualLayerManager { Name = "PART_VisualLayerManager", Child = presenter };
            scope.Register(presenter.Name, presenter);
            scope.Register(layers.Name, layers);
            return layers;
        })
    };

    private static async Task<AtomDialog> WaitForOpenSetupAsync(Window window)
    {
        var shell = Assert.Single(window.GetVisualDescendants().OfType<AtomDialog>());
        // AtomUI ignores button actions until the opening transition finishes.
        var opened = false;
        void OnOpened(object? sender, EventArgs args) => opened = true;
        shell.Opened += OnOpened;
        try
        {
            await WaitForUiAsync(window, () => opened);
            return shell;
        }
        finally
        {
            shell.Opened -= OnOpened;
        }
    }

    private static async Task WaitForUiAsync(Window window, Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!ready())
        {
            Layout(window);
            await Task.Delay(10, timeout.Token);
        }
        Layout(window);
    }

    [Fact]
    public Task SidebarOpensValidationAndThePageBindsRunCancellationAndRecordDetails() =>
        headless.Session.Dispatch(async () =>
        {
            const string regionName = "ContentRegion";
            var project = new CurrentProjectService();
            var service = new ControlledValidationService();
            var registrations = new ServiceCollection();
            registrations.AddNavigationSupport(new NavigationOptions { LoadingIndicatorDelay = TimeSpan.Zero })
                .RegisterNavigation<OtherView, ViewModelBase>("Other");
            App.RegisterXptValidationNavigation(registrations);
            registrations.AddSingleton<ICurrentProjectService>(project);
            registrations.AddSingleton<IXptValidationService>(service);
            registrations.AddSingleton<IDialogHostService>(ConfirmedValidationDialog.Instance);
            registrations.AddSingleton<IProjectConfigService>(NoOpProjectConfigService.Instance);
            registrations.AddSingleton<IXptValidationStore>(new MemoryValidationStore());
            using var services = registrations.BuildServiceProvider();
            var navigation = services.GetRequiredService<IRegionManager>();
            var items = MainWindowViewModel.BuildSidebarItems();
            var fileGroup = Assert.Single(items, item => item.Key == "File");
            Assert.Contains(fileGroup.Items, item => item.Key == "Xpt");
            var entry = Assert.Single(fileGroup.Items, item => item.Key == XptValidationViewModel.NavigationKey);
            Assert.Equal(UiText.Get(UiTextKey.XptValidationResults), entry.Label);
            fileGroup.IsExpanded = true;
            var sidebar = new Sidebar { ItemsSource = items };
            ArcMotion.SetLevel(sidebar, ArcMotionLevel.Off);
            var host = new ContentControl();
            RegionManager.SetServiceProvider(host, services);
            RegionManager.SetRegionName(host, regionName);
            var window = CreateOverlayWindow();
            window.Content = new DockPanel { Children = { sidebar, host } };
            DockPanel.SetDock(sidebar, Dock.Left);
            try
            {
                window.Show();
                Layout(window);
                Task<NavigationResult>? navigationTask = null;
                sidebar.ItemInvoked += (_, args) => navigationTask = navigation.RequestNavigateAsync(regionName, args.Item.Key!);
                sidebar.OnViewClicked(sidebar.RowOf(entry)!.Node);
                Assert.NotNull(navigationTask);
                var result = await navigationTask.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(result.IsFailed, result.Exception?.ToString());
                Layout(window);
                Assert.Equal(entry.Key, sidebar.SelectedKey);
                var view = Assert.Single(host.GetVisualDescendants().OfType<XptValidationView>());
                var vm = Assert.IsType<XptValidationViewModel>(view.DataContext);
                var combo = Assert.Single(view.GetLogicalDescendants().OfType<AtomComboBox>());
                var start = Assert.Single(view.GetLogicalDescendants().OfType<AtomButton>(), b => b.Command == vm.ValidateCommand);
                var cancel = Assert.Single(view.GetLogicalDescendants().OfType<AtomButton>(), b => b.Command == vm.CancelValidationCommand);
                var progress = Assert.Single(view.GetLogicalDescendants().OfType<ProgressBar>());
                var findings = Assert.IsType<RecordTable>(view.FindControl<RecordTable>("FindingsTable"));
                Assert.Equal(0, findings.SourceItemCount);
                Assert.Empty(window.OwnedWindows);

                Assert.False(start.IsEffectivelyEnabled);
                Assert.False(cancel.IsVisible);
                AssertStatus(UiTextKey.XptValidationSelectProject);
                project.CurrentProject = new Project { Id = 1 };
                Assert.True(start.IsEffectivelyEnabled);
                Assert.Same(vm.SelectedDataType, combo.SelectedItem);
                combo.SelectedIndex = 1;
                Assert.Equal(CdiscDataType.Adam, vm.SelectedDataType?.Value);
                Assert.Equal(CdiscDataType.Sdtm, project.CdiscDataType);

                var first = RowFinding("ts1.xpt", 2);
                var second = RowFinding("ts2.xpt", 1) with { Severity = DiagnosticType.Warning };
                var define = new XptValidationFinding(true, "define.xml", "TEST-DEFINE", DiagnosticType.Reject,
                    "Define diagnostic", "Define explanation", ["TESTVAR"], [new("Line Number", "42")], null);
                var metadata = new XptValidationFinding(false, "TS", "TEST-METADATA", DiagnosticType.Notice,
                    "XPT metadata diagnostic", null, [], [new("Variable", "TSGRPID")], null);
                var run = Run(first, second, define, metadata);
                var initial = ((IAsyncRelayCommand)start.Command!).ExecuteAsync(null);
                Assert.Equal(CdiscDataType.Adam, service.Runs[0].Type);
                Assert.True(progress.IsVisible);
                Assert.True(cancel.IsVisible);
                Assert.True(cancel.IsEffectivelyEnabled);
                Assert.False(start.IsEffectivelyEnabled);
                AssertStatus(UiTextKey.XptValidationRunning);
                cancel.Command!.Execute(null);
                Assert.True(service.Runs[0].Token.IsCancellationRequested);
                Assert.False(cancel.IsEffectivelyEnabled);
                AssertStatus(UiTextKey.XptValidationCancelling);
                service.Runs[0].Completion.SetResult(run);
                await initial;
                AssertStatus(UiTextKey.XptValidationCancelled);
                Assert.Empty(vm.Findings);
                Assert.False(progress.IsVisible);
                Assert.False(cancel.IsVisible);

                var current = vm.ValidateCommand.ExecuteAsync(null);
                service.Runs[1].Completion.SetResult(run);
                await current;
                Assert.Equal(4, vm.SummaryRows.Count);
                vm.SelectedViewModeOption = vm.ViewModeOptions[1];
                Layout(window);
                AssertStatus(UiTextKey.XptValidationCompleted, 3, 1);
                Assert.Same(run.Findings, findings.ItemsSource);
                Assert.Equal(4, findings.SourceItemCount);
                Assert.Equal(new[]
                {
                    UiTextKey.XptValidationSource, UiTextKey.XptValidationSourceKind, UiTextKey.XptValidationRule,
                    UiTextKey.XptValidationSeverity, UiTextKey.XptValidationMessage, UiTextKey.XptValidationRecordNumber,
                    UiTextKey.XptValidationRelatedVariables, UiTextKey.XptValidationValues, UiTextKey.Actions
                }.Select(UiText.Get), findings.Columns.Select(column =>
                    Assert.Single(ColumnHeader(findings, column).GetVisualDescendants().OfType<TextBlock>()).Text));
                AssertFindingCells(findings, first, "ts1.xpt", "XPT", first.RuleId, first.Message, "2", "DOMAIN", null);
                AssertFindingCells(findings, define, "define.xml", "Define.xml", define.RuleId, define.Message, null, null, "42");
                AssertFindingCells(findings, metadata, "TS", "XPT", metadata.RuleId, metadata.Message, null, null, "TSGRPID");
                AssertSeverityTag(FindingCell(findings, first, 3), "Error", "error");
                AssertSeverityTag(FindingCell(findings, second, 3), "Warning", "warning");
                AssertSeverityTag(FindingCell(findings, define, 3), "Reject", "error");
                AssertSeverityTag(FindingCell(findings, metadata, 3), "Notice", "default");
                Click(window, FindingCell(findings, first, 0));
                Assert.Empty(window.OwnedWindows);
                Assert.Empty(service.Reads);
                Assert.Null(vm.DetailFinding);

                ClearFilterFromHeader(window, findings, 3, afterSearch: "error");
                Assert.Same(first, findings.SelectedItem);
                ApplyFilterFromHeader(window, findings, 3, "warning");
                Assert.Same(second, Assert.Single(findings.ItemsSource!.Cast<XptValidationFinding>()));
                Assert.Same(run.Findings, findings.SourceItems);
                Assert.Null(findings.SelectedItem);
                var secondDialog = OpenDetail(window, findings, second);
                AssertSeverityTag(secondDialog, "Warning", "warning");
                Assert.Same(second, Assert.Single(service.Reads).Finding);
                XptValidationCell[] original =
                [
                    new("STUDYID", "SYNTHETIC", false), new("DOMAIN", "DM", true),
                    new("TSSEQ", "99", false), new("TSGRPID", null, false)
                ];
                service.Reads[0].Completion.SetResult(original);
                secondDialog.Width = 640;
                Layout(secondDialog);
                Assert.Contains(Preview(secondDialog).Children.OfType<TextBlock>(), text => text.Text == vm.PreviewRecordText);
                Assert.Contains(Preview(secondDialog).Children.OfType<SelectableTextBlock>(), text => text.Text == second.VariableNames && text.IsEffectivelyVisible);
                var table = AssertRecordTable(RecordHost(secondDialog), original);
                AssertHorizontalScroll(secondDialog, table);
                secondDialog.Close();
                AssertDialogClosed(window, secondDialog, vm);
                findings.ClearAllFilters();
                Assert.Same(run.Findings, findings.ItemsSource);

                var firstDialog = OpenDetail(window, findings, first);
                Assert.Same(first, vm.DetailFinding);
                Assert.True(Preview(firstDialog).IsEffectivelyVisible);
                Assert.Same(first, service.Reads[1].Finding);
                AssertLoadingWithoutTable(firstDialog);
                CloseDetail(firstDialog);
                AssertDialogClosed(window, firstDialog, vm);
                Assert.True(service.Reads[1].Token.IsCancellationRequested);

                var reopened = OpenDetail(window, findings, first);
                AssertLoadingWithoutTable(reopened);
                XptValidationCell[] replacement = [new("DOMAIN", "TS", true), new("TSSEQ", "7", false)];
                service.Reads[2].Completion.SetResult(replacement);
                service.Reads[1].Completion.SetResult([new("STALE", "old", true)]);
                Layout(reopened);
                AssertRecordTable(RecordHost(reopened), replacement);
                reopened.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Layout(window);
                AssertDialogClosed(window, reopened, vm);

                var recordColumn = Assert.IsType<TableViewColumn>(findings.Columns[5]);
                recordColumn.SetFilter([string.Empty]);
                Assert.Equal(new[] { define, metadata }, findings.ItemsSource!.Cast<XptValidationFinding>());
                var defineDialog = OpenDetail(window, findings, define);
                Assert.Same(define, vm.DetailFinding);
                Assert.False(Preview(defineDialog).IsEffectivelyVisible);
                Assert.Empty(vm.PreviewCells);
                Assert.Empty(RecordHost(defineDialog).GetVisualDescendants().OfType<RecordTable>());
                Assert.Equal(3, service.Reads.Count);
                Assert.Contains(defineDialog.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.Text == define.Message && text.IsEffectivelyVisible);
                Assert.Contains(defineDialog.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.Text == "42" && text.IsEffectivelyVisible);
                Assert.DoesNotContain(defineDialog.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.Text == define.VariableNames && text.IsEffectivelyVisible);
                CloseDetail(defineDialog);

                var metadataDialog = OpenDetail(window, findings, metadata);
                Assert.Same(metadata, vm.DetailFinding);
                Assert.False(Preview(metadataDialog).IsEffectivelyVisible);
                Assert.Empty(RecordHost(metadataDialog).GetVisualDescendants().OfType<RecordTable>());
                Assert.Equal(3, service.Reads.Count);
                Assert.Contains(metadataDialog.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.Text == "TSGRPID" && text.IsEffectivelyVisible);
                CloseDetail(metadataDialog);
                recordColumn.ClearFilter();

                var departingDialog = OpenDetail(window, findings, first);
                var readOnDeparture = service.Reads[3];
                var away = await navigation.RequestNavigateAsync(regionName, "Other").WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(away.IsFailed, away.Exception?.ToString());
                Layout(window);
                Assert.Single(host.GetVisualDescendants().OfType<OtherView>());
                AssertDialogClosed(window, departingDialog, vm);
                Assert.True(readOnDeparture.Token.IsCancellationRequested);
                readOnDeparture.Completion.SetResult(original);
                Layout(window);
                Assert.Empty(vm.PreviewCells);
                Assert.Empty(vm.Findings);
                Assert.Empty(host.GetVisualDescendants().OfType<RecordTable>());
                Assert.False(vm.ValidateCommand.CanExecute(null));

                void AssertLoadingWithoutTable(Window dialog)
                {
                    Layout(dialog);
                    Assert.Empty(RecordHost(dialog).GetVisualDescendants().OfType<RecordTable>());
                    var expected = UiText.Get(UiTextKey.XptValidationPreviewLoading);
                    Assert.Equal(expected, vm.PreviewStatusText);
                    Assert.Contains(Preview(dialog).Children.OfType<TextBlock>(), text => text.Text == expected && text.IsEffectivelyVisible);
                }

                void AssertStatus(UiTextKey key, params object[] values)
                {
                    Assert.Equal(string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.Get(key), values), vm.StatusText);
                    Assert.Contains(view.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == vm.StatusText);
                }
            }
            finally
            {
                window.Close();
            }
            return true;
        }, CancellationToken.None);

    [Theory]
    [InlineData("missing")]
    [InlineData("empty")]
    [InlineData("failed")]
    public Task EmptyOrFailedPreviewDoesNotRetainThePreviousRecord(string result) =>
        headless.Session.Dispatch(async () =>
        {
            var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
            var service = new ControlledValidationService();
            var vm = new XptValidationViewModel(project, service, new MemoryValidationStore(), ConfirmedValidationDialog.Instance, NoOpProjectConfigService.Instance);
            var view = new XptValidationView { DataContext = vm };
            var window = new Window { Width = 700, Height = 540, Content = view };
            try
            {
                await vm.OnNavigatedToAsync(null!);
                window.Show();
                var first = RowFinding("ts1.xpt", 1);
                var next = RowFinding("ts2.xpt", 2);
                var validation = vm.ValidateCommand.ExecuteAsync(null);
                Assert.Single(service.Runs).Completion.SetResult(Run(first, next));
                await validation;
                vm.SelectedViewModeOption = vm.ViewModeOptions[1];
                Layout(window);
                var findings = Assert.IsType<RecordTable>(view.FindControl<RecordTable>("FindingsTable"));
                var firstDialog = OpenDetail(window, findings, first);
                XptValidationCell[] original = [new("DOMAIN", "TS", true)];
                Assert.Single(service.Reads).Completion.SetResult(original);
                Layout(firstDialog);
                AssertRecordTable(RecordHost(firstDialog), original);
                CloseDetail(firstDialog);
                AssertDialogClosed(window, firstDialog, vm);

                var nextDialog = OpenDetail(window, findings, next);
                var tableHost = RecordHost(nextDialog);
                var preview = Preview(nextDialog);
                var completion = service.Reads[1].Completion;
                var error = new IOException("Synthetic read failure");
                var status = result == "failed"
                    ? string.Format(UiText.Get(UiTextKey.XptValidationPreviewFailed), error.Message)
                    : UiText.Get(UiTextKey.XptValidationPreviewUnavailable);
                if (result == "failed")
                    completion.SetException(error);
                else
                    completion.SetResult(result == "missing" ? null : []);
                Layout(nextDialog);

                Assert.True(preview.IsEffectivelyVisible);
                Assert.Empty(vm.PreviewCells);
                Assert.Empty(tableHost.GetVisualDescendants().OfType<RecordTable>());
                Assert.Equal(0, tableHost.Bounds.Height);
                Assert.Equal(status, vm.PreviewStatusText);
                Assert.Contains(preview.Children.OfType<TextBlock>(), text => text.Text == status && text.IsEffectivelyVisible);
            }
            finally
            {
                await vm.OnUnloadAsync(CancellationToken.None);
                window.Close();
            }
            return true;
        }, CancellationToken.None);

    [Theory]
    [InlineData("project")]
    [InlineData("page type")]
    [InlineData("project type")]
    [InlineData("departure")]
    public Task ContextChangesCannotPublishAnOlderRun(string change) =>
        headless.Session.Dispatch(async () =>
        {
            var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
            var service = new ControlledValidationService();
            var vm = new XptValidationViewModel(project, service, new MemoryValidationStore(), ConfirmedValidationDialog.Instance, NoOpProjectConfigService.Instance);
            await vm.OnNavigatedToAsync(null!);
            try
            {
                var old = vm.ValidateCommand.ExecuteAsync(null);
                var request = Assert.Single(service.Runs);
                switch (change)
                {
                    case "project": project.CurrentProject = new Project { Id = 2 }; break;
                    case "page type": vm.SelectedDataType = vm.DataTypes[1]; break;
                    case "project type": project.CdiscDataType = CdiscDataType.Adam; break;
                    case "departure": await vm.OnNavigatedFromAsync(null!); break;
                }
                Assert.True(request.Token.IsCancellationRequested);
                Assert.False(vm.IsRunning);
                Assert.Null(vm.Run);
                if (change == "departure")
                    await vm.OnNavigatedToAsync(null!);

                var current = vm.ValidateCommand.ExecuteAsync(null);
                Assert.Same(project.CurrentProject, service.Runs[1].Project);
                Assert.Equal(change is "page type" or "project type" ? CdiscDataType.Adam : CdiscDataType.Sdtm,
                    service.Runs[1].Type);
                request.Completion.SetResult(Run(RowFinding("old.xpt", 1)));
                await old;
                Assert.True(vm.IsRunning);
                Assert.Empty(vm.Findings);
                var expected = Run();
                service.Runs[1].Completion.SetResult(expected);
                await current;
                Assert.Same(expected, vm.Run);
                Assert.False(vm.IsRunning);
                Assert.Equal(UiText.Get(UiTextKey.XptValidationNoFindings), vm.StatusText);
            }
            finally
            {
                await vm.OnUnloadAsync(CancellationToken.None);
            }
            return true;
        }, CancellationToken.None);

    [Theory]
    [InlineData("project")]
    [InlineData("page type")]
    [InlineData("project type")]
    public Task ContextChangesCloseTheDialogAndCancelItsRead(string change) =>
        headless.Session.Dispatch(async () =>
        {
            var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
            var service = new ControlledValidationService();
            var vm = new XptValidationViewModel(project, service, new MemoryValidationStore(), ConfirmedValidationDialog.Instance, NoOpProjectConfigService.Instance);
            var view = new XptValidationView { DataContext = vm };
            var window = new Window { Width = 700, Height = 540, Content = view };
            try
            {
                await vm.OnNavigatedToAsync(null!);
                window.Show();
                var finding = RowFinding("ts.xpt", 1);
                var validation = vm.ValidateCommand.ExecuteAsync(null);
                Assert.Single(service.Runs).Completion.SetResult(Run(finding));
                await validation;
                vm.SelectedViewModeOption = vm.ViewModeOptions[1];
                Layout(window);
                var findings = Assert.IsType<RecordTable>(view.FindControl<RecordTable>("FindingsTable"));
                var dialog = OpenDetail(window, findings, finding);
                var read = Assert.Single(service.Reads);

                switch (change)
                {
                    case "project": project.CurrentProject = new Project { Id = 2 }; break;
                    case "page type": vm.SelectedDataType = vm.DataTypes[1]; break;
                    case "project type": project.CdiscDataType = CdiscDataType.Adam; break;
                }
                Layout(window);
                AssertDialogClosed(window, dialog, vm);
                Assert.Empty(vm.Findings);
                Assert.Equal(0, findings.SourceItemCount);
                Assert.True(read.Token.IsCancellationRequested);
                read.Completion.SetResult([new("STALE", "old", true)]);
                Layout(window);
                Assert.Empty(vm.PreviewCells);
                Assert.Empty(window.OwnedWindows);
            }
            finally
            {
                await vm.OnUnloadAsync(CancellationToken.None);
                window.Close();
            }
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task SavedResultsReturnAfterReopeningAndOnlySuccessfulValidationReplacesThem() =>
        headless.Session.Dispatch(async () =>
        {
            using var database = new ValidationDatabase();
            var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
            var validator = new ControlledValidationService();
            var finding = RowFinding("ts.xpt", 7);
            var original = Run(finding);
            var vm = new XptValidationViewModel(project, validator, database.OpenStore(), ConfirmedValidationDialog.Instance, NoOpProjectConfigService.Instance);
            await vm.OnNavigatedToAsync(null!);
            var firstValidation = vm.ValidateCommand.ExecuteAsync(null);
            Assert.Single(validator.Runs).Completion.SetResult(original);
            await firstValidation;
            var firstSnapshot = Assert.IsType<XptValidationSnapshot>(vm.Snapshot);
            Assert.Same(original, firstSnapshot.Run);
            await vm.OnNavigatedFromAsync(null!);
            Assert.Empty(vm.Findings);

            // Recreate both the view model and the store (the SQLite connection was closed after saving).
            var restored = new XptValidationViewModel(project, validator, database.OpenStore(), ConfirmedValidationDialog.Instance, NoOpProjectConfigService.Instance);
            var view = new XptValidationView { DataContext = restored };
            var window = new Window { Width = 1050, Height = 630, Content = view };
            try
            {
                await restored.OnNavigatedToAsync(null!);
                Assert.Single(validator.Runs);
                Assert.Equal(firstSnapshot.CompletedAt, restored.Snapshot?.CompletedAt);
                Assert.Contains(UiText.Get(UiTextKey.XptValidationLastCompleted).Split('{')[0], restored.ConfigurationText);
                var savedFinding = Assert.Single(restored.Findings);
                Assert.NotSame(finding, savedFinding);
                Assert.Equal(finding.Record, savedFinding.Record);
                Assert.Equal(finding.Variables, savedFinding.Variables);
                restored.SelectedViewModeOption = restored.ViewModeOptions[1];
                window.Show();
                Layout(window);
                var table = Assert.IsType<RecordTable>(view.FindControl<RecordTable>("FindingsTable"));
                var dialog = OpenDetail(window, table, savedFinding);
                Assert.Same(savedFinding, Assert.Single(validator.Reads).Finding);
                CloseDetail(dialog);
                AssertDialogClosed(window, dialog, restored);

                foreach (var outcome in new[] { "cancelled", "failed", "no files", "save failed" })
                {
                    var validation = restored.ValidateCommand.ExecuteAsync(null);
                    var request = validator.Runs[^1];
                    Assert.Same(savedFinding, Assert.Single(restored.Findings));
                    switch (outcome)
                    {
                        case "cancelled":
                            restored.CancelValidationCommand.Execute(null);
                            Assert.True(request.Token.IsCancellationRequested);
                            request.Completion.SetResult(Run());
                            break;
                        case "failed":
                            request.Completion.SetException(new InvalidOperationException("Synthetic failure"));
                            break;
                        case "no files":
                            request.Completion.SetResult(null);
                            break;
                        case "save failed":
                            database.Execute("""
                                CREATE TRIGGER "RejectTestSnapshot" BEFORE UPDATE ON "XptValidationSnapshot"
                                BEGIN SELECT RAISE(ABORT, 'Synthetic write failure'); END;
                                """);
                            request.Completion.SetResult(Run());
                            break;
                    }
                    await validation;
                    Assert.Same(savedFinding, Assert.Single(restored.Findings));
                    Assert.Contains(UiText.Get(UiTextKey.XptValidationShowingSaved), restored.StatusText);
                    var stillSaved = await database.OpenStore().LoadAsync(1, CdiscDataType.Sdtm, default);
                    Assert.Equal(firstSnapshot.CompletedAt, stillSaved?.CompletedAt);
                    Assert.Equal(finding.Record, Assert.Single(stillSaved!.Run.Findings).Record);
                }

                database.Execute("DROP TRIGGER [RejectTestSnapshot]");
                var replacement = restored.ValidateCommand.ExecuteAsync(null);
                validator.Runs[^1].Completion.SetResult(Run());
                await replacement;
                Assert.Empty(restored.Findings);
                Assert.Equal(UiText.Get(UiTextKey.XptValidationNoFindings), restored.StatusText);
                var reopened = Assert.IsType<XptValidationSnapshot>(await database.OpenStore().LoadAsync(1, CdiscDataType.Sdtm, default));
                Assert.Empty(reopened.Run.Findings);
                Assert.Equal(restored.Snapshot?.CompletedAt, reopened.CompletedAt);
            }
            finally
            {
                await restored.OnUnloadAsync(default);
                window.Close();
            }
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task SavedResultsLoadForTheSelectedProjectAndDataTypeOnly() => headless.Session.Dispatch(async () =>
    {
        using var database = new ValidationDatabase();
        var store = database.OpenStore();
        var completed = DateTimeOffset.UtcNow;
        await store.SaveAsync(1, CdiscDataType.Sdtm, new(Run(RowFinding("first-sdtm.xpt", 1)), completed), default);
        await store.SaveAsync(1, CdiscDataType.Adam, new(Run(RowFinding("first-adam.xpt", 2)), completed), default);
        await store.SaveAsync(2, CdiscDataType.Sdtm, new(Run(RowFinding("second-sdtm.xpt", 3)), completed), default);
        var projects = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
        var validator = new ControlledValidationService();
        var vm = new XptValidationViewModel(projects, validator, store, ConfirmedValidationDialog.Instance, NoOpProjectConfigService.Instance);
        try
        {
            await vm.OnNavigatedToAsync(null!);
            Assert.Equal("first-sdtm.xpt", Assert.Single(vm.Findings).Source);
            await SelectAsync(() => vm.SelectedDataType = vm.DataTypes[1]);
            Assert.Equal("first-adam.xpt", Assert.Single(vm.Findings).Source);
            await SelectAsync(() => projects.CurrentProject = new Project { Id = 2 });
            Assert.Null(vm.Snapshot); // Project two has no ADaM snapshot.
            await SelectAsync(() => vm.SelectedDataType = vm.DataTypes[0]);
            Assert.Equal("second-sdtm.xpt", Assert.Single(vm.Findings).Source);
            await SelectAsync(() => projects.CurrentProject = new Project { Id = 1 });
            Assert.Equal("first-sdtm.xpt", Assert.Single(vm.Findings).Source);
            Assert.Empty(validator.Runs);
        }
        finally
        {
            await vm.OnUnloadAsync(default);
        }

        database.Execute("DELETE FROM [Project] WHERE [Id] = 1");
        Assert.Null(await store.LoadAsync(1, CdiscDataType.Sdtm, default));
        Assert.Null(await store.LoadAsync(1, CdiscDataType.Adam, default));
        Assert.NotNull(await store.LoadAsync(2, CdiscDataType.Sdtm, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(1, CdiscDataType.Sdtm, new(Run(), completed), default));
        Assert.Null(await store.LoadAsync(1, CdiscDataType.Sdtm, default));
        return true;

        async Task SelectAsync(Action select)
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler whenReady = (_, _) =>
            {
                if (vm.ValidateCommand.CanExecute(null))
                    ready.TrySetResult();
            };
            vm.ValidateCommand.CanExecuteChanged += whenReady;
            try
            {
                select();
                if (!vm.ValidateCommand.CanExecute(null))
                    await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(vm.ValidateCommand.CanExecute(null));
            }
            finally
            {
                vm.ValidateCommand.CanExecuteChanged -= whenReady;
            }
        }
    }, CancellationToken.None);

    [Fact]
    public Task LateRestoreCannotReplaceResultsForANewerContext() => headless.Session.Dispatch(async () =>
    {
        var first = new TaskCompletionSource<XptValidationSnapshot?>();
        var next = new TaskCompletionSource<XptValidationSnapshot?>();
        CancellationToken cancelled = default;
        var store = new MemoryValidationStore((id, _, token) =>
        {
            if (id != 1)
                return next.Task;
            cancelled = token;
            return first.Task;
        });
        var projects = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
        var vm = new XptValidationViewModel(projects, new ControlledValidationService(), store, ConfirmedValidationDialog.Instance, NoOpProjectConfigService.Instance);
        var restore = vm.OnNavigatedToAsync(null!);
        Assert.False(vm.ValidateCommand.CanExecute(null));
        try
        {
            projects.CurrentProject = new Project { Id = 2 };
            Assert.True(cancelled.IsCancellationRequested);
            var current = new XptValidationSnapshot(Run(RowFinding("current.xpt", 1)), DateTimeOffset.UtcNow);
            next.SetResult(current);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(current, vm.Snapshot);
            first.SetResult(new XptValidationSnapshot(Run(RowFinding("stale.xpt", 1)), DateTimeOffset.UtcNow));
            await restore;
            Assert.Same(current, vm.Snapshot);
        }
        finally
        {
            await vm.OnUnloadAsync(default);
        }
        return true;
    }, CancellationToken.None);

    private static TableViewCell FindingCell(RecordTable table, XptValidationFinding finding, int index)
    {
        var row = Assert.Single(table.GetVisualDescendants().OfType<TableViewRow>(), item => ReferenceEquals(item.Content, finding));
        return Assert.Single(row.GetVisualDescendants().OfType<TableViewCell>(), cell => cell.Column == table.Columns[index]);
    }

    private static AtomTag AssertSeverityTag(Control container, string text, string color)
    {
        var tag = Assert.Single(container.GetVisualDescendants().OfType<AtomTag>());
        Assert.Equal(text, tag.Text);
        Assert.Equal(color, tag.TagColor);
        Assert.True(tag.IsEffectivelyVisible);
        return tag;
    }

    private static void AssertFindingCells(RecordTable table, XptValidationFinding finding, params string?[] expected)
    {
        var columns = table.Columns.Select((column, index) => (column, index))
            .Where(item => item.column.CellTemplate is null).Select(item => item.index).ToArray();
        Assert.Equal(expected.Length, columns.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            var cell = FindingCell(table, finding, columns[i]);
            Assert.Equal(expected[i], cell.Content);
            if (expected[i] is { } value)
                Assert.Equal(value, Assert.Single(cell.GetVisualDescendants().OfType<TextBlock>()).Text);
        }
    }

    private static Window OpenDetail(Window owner, RecordTable table, XptValidationFinding finding)
    {
        Layout(owner);
        Assert.Empty(owner.OwnedWindows);
        var button = Assert.Single(FindingCell(table, finding, table.Columns.Count - 1).GetVisualDescendants().OfType<AtomButton>());
        Assert.Equal(UiText.Get(UiTextKey.XptValidationViewDetail), button.Content);
        Assert.Equal(AtomButtonType.Link, button.ButtonType);
        Click(owner, button);
        var dialog = Assert.Single(owner.OwnedWindows);
        Assert.Same(owner, dialog.Owner);
        Layout(dialog);
        Assert.True(dialog.IsVisible);
        return dialog;
    }

    private static void CloseDetail(Window dialog)
    {
        var button = Assert.Single(dialog.GetVisualDescendants().OfType<AtomButton>(), item => item.IsCancel);
        Assert.Equal(UiText.Get(UiTextKey.Close), button.Content);
        Click(dialog, button);
    }

    private static void Click(Window window, Control control)
    {
        var point = Assert.NotNull(control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window));
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static void ApplyFilterFromHeader(Window window, RecordTable table, int index, string text)
    {
        var (flyout, icon) = OpenFilterFromHeader(window, table, index);
        Assert.Single(flyout.GetVisualDescendants().OfType<AtomLineEdit>()).Text = text;
        Layout(window);
        Click(window, Assert.Single(flyout.GetVisualDescendants().OfType<AtomButton>(), button => Equals(button.Content, "确定")));
        Layout(window);
        Assert.True(Assert.IsType<TableViewColumn>(table.Columns[index]).IsFiltered);
        Assert.Same(ThemeBrushes.Link, icon.Fill);
    }

    private static void ClearFilterFromHeader(Window window, RecordTable table, int index, string afterSearch)
    {
        ApplyFilterFromHeader(window, table, index, afterSearch);
        var (flyout, icon) = OpenFilterFromHeader(window, table, index);
        Click(window, Assert.Single(flyout.GetVisualDescendants().OfType<AtomButton>(), button => Equals(button.Content, "清除筛选")));
        Layout(window);
        Assert.False(Assert.IsType<TableViewColumn>(table.Columns[index]).IsFiltered);
        Assert.Same(ThemeBrushes.MutedText, icon.Fill);
        Assert.Same(table.SourceItems, table.ItemsSource);
    }

    private static (ExcelFilterFlyout Flyout, FilterGeometryIcon Icon) OpenFilterFromHeader(Window window, RecordTable table, int index)
    {
        Layout(window);
        var icon = Assert.Single(ColumnHeader(table, table.Columns[index]).GetVisualDescendants().OfType<FilterGeometryIcon>());
        Click(window, icon);
        Layout(window);
        return (Assert.Single(window.GetVisualDescendants().OfType<ExcelFilterFlyout>()), icon);
    }

    private static StackPanel Preview(Window dialog) =>
        Assert.Single(dialog.GetVisualDescendants().OfType<StackPanel>(), panel => panel.Name == "RecordPreview");

    private static ContentControl RecordHost(Window dialog) =>
        Assert.Single(dialog.GetVisualDescendants().OfType<ContentControl>(), control => control.Name == "RecordTableHost");

    private static void AssertDialogClosed(Window owner, Window dialog, XptValidationViewModel vm)
    {
        Assert.False(dialog.IsVisible);
        Assert.Empty(owner.OwnedWindows);
        Assert.Null(dialog.Content);
        Assert.Null(vm.DetailFinding);
        Assert.Null(vm.PreviewStatusText);
        Assert.Empty(vm.PreviewCells);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ValidationHeadersSurviveTableTemplateRebuild(bool recordPreview) =>
        headless.Session.Dispatch(() =>
        {
            var view = recordPreview ? null : new XptValidationView();
            var table = view is null
                ? Assert.IsType<RecordTable>(XptValidationView.RecordTableTemplate.Build(new XptValidationCell[]
                    { new("DOMAIN", "DM", true), new("STUDYID", "SYNTHETIC", false) }))
                : Assert.IsType<RecordTable>(view.FindControl<RecordTable>("FindingsTable"));
            var window = new Window { Width = 700, Height = 540, Content = (Control?)view ?? table };
            try
            {
                window.Show();
                Layout(window);
                var original = table.Columns.Select(column => ColumnHeader(table, column)).ToArray();
                var originalText = original.Select(HeaderText).ToArray();
                var template = table.Template;
                table.Template = new FuncControlTemplate<RecordTable>((_, _) => new Border());
                Layout(window);
                table.Template = template;
                Layout(window);
                for (var i = 0; i < original.Length; i++)
                {
                    var rebuilt = ColumnHeader(table, table.Columns[i]);
                    Assert.NotSame(original[i], rebuilt);
                    var text = HeaderText(rebuilt);
                    Assert.NotSame(originalText[i], text);
                    Assert.Equal(originalText[i].Text, text.Text);
                }
                var target = recordPreview ? table.Columns[0] : table.Columns[^1];
                Assert.Equal(recordPreview ? "DOMAIN" : UiText.Get(UiTextKey.Actions), HeaderText(ColumnHeader(table, target)).Text);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);

    [Fact]
    public Task DetailLinkStaysAtTheRightEdgeAndOpensTheCorrectRowWhileScrolling() =>
        headless.Session.Dispatch(async () =>
        {
            var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
            var service = new ControlledValidationService();
            var vm = new XptValidationViewModel(project, service, new MemoryValidationStore(), ConfirmedValidationDialog.Instance, NoOpProjectConfigService.Instance);
            var view = new XptValidationView { DataContext = vm };
            var table = Assert.IsType<RecordTable>(view.FindControl<RecordTable>("FindingsTable"));
            var window = new Window { Width = 640, Height = 440, Content = view };
            try
            {
                await vm.OnNavigatedToAsync(null!);
                window.Show();
                var first = RowFinding("ts1.xpt", 2);
                var second = RowFinding("ts2.xpt", 7);
                var later = RowFinding("ts3.xpt", 9);
                var validation = vm.ValidateCommand.ExecuteAsync(null);
                service.Runs[0].Completion.SetResult(Run([first, second,
                    .. Enumerable.Range(0, 100).Select(i => RowFinding("synthetic.xpt", i + 1)), later]));
                await validation;
                vm.SelectedViewModeOption = vm.ViewModeOptions[1];
                Layout(window);

                var scroll = Assert.Single(table.GetVisualDescendants().OfType<ScrollViewer>(),
                    viewer => viewer.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto);
                var header = ColumnHeader(table, table.Columns[^1]);
                var edgeOverlay = Assert.Single(table.GetVisualDescendants().OfType<DataGridFrozenEdgeOverlay>());
                Assert.False(edgeOverlay.IsHitTestVisible);
                Assert.Equal(UiText.Get(UiTextKey.Actions), HeaderText(header).Text);
                var sourceHeader = ColumnHeader(table, table.Columns[0]);
                var max = scroll.Extent.Width - scroll.Viewport.Width;
                Assert.True(max > sourceHeader.Bounds.Width);
                var sourceStart = Left(sourceHeader);
                AssertFrozen(first);
                AssertFrozen(second);
                AssertFrozenEdge(hasShadow: true);
                var covered = Assert.IsType<RectangleGeometry>(FindingCell(table, second, table.Columns.Count - 2).Clip);
                Assert.Equal(0, covered.Rect.Width);

                scroll.Offset = new Vector(max / 2, 0);
                Layout(window);
                Assert.InRange(Left(sourceHeader), sourceStart - max / 2 - 1, sourceStart - max / 2 + 1);
                AssertFrozen(second);
                AssertFrozenEdge(hasShadow: true);
                var dialog = OpenDetail(window, table, second);
                Assert.Same(second, vm.DetailFinding);
                Assert.Same(second, Assert.Single(service.Reads).Finding);
                dialog.Close();
                AssertDialogClosed(window, dialog, vm);
                Assert.True(service.Reads[0].Token.IsCancellationRequested);
                service.Reads[0].Completion.SetResult(null);

                scroll.Offset = new Vector(max, 0);
                Layout(window);
                AssertFrozen(first);
                AssertFrozenEdge(hasShadow: false);
                Assert.Null(FindingCell(table, first, table.Columns.Count - 2).Clip);
                window.Width = 800;
                Layout(window);
                AssertFrozen(first);
                scroll.Offset = default;
                Layout(window);
                AssertFrozen(first);
                Assert.InRange(Left(sourceHeader), sourceStart - 1, sourceStart + 1);

                var rows = Assert.Single(scroll.GetVisualDescendants().OfType<ScrollViewer>(),
                    viewer => viewer.Name == "PART_ScrollViewer");
                Assert.DoesNotContain(table.GetRealizedContainers(), container => ReferenceEquals(container.DataContext, later));
                var maxY = rows.Extent.Height - rows.Viewport.Height;
                Assert.True(maxY > 0);
                var verticalBar = Assert.Single(table.GetVisualDescendants().OfType<ScrollBar>(),
                    bar => bar.Orientation == Orientation.Vertical && bar.TemplatedParent == table);
                Assert.True(verticalBar.IsEffectivelyEnabled);
                scroll.Offset = new Vector((scroll.Extent.Width - scroll.Viewport.Width) / 2, 0);
                rows.Offset = new Vector(0, maxY);
                Layout(window);
                AssertFrozen(later);
                AssertFrozenEdge(hasShadow: true);
                Assert.True(Left(verticalBar) >= Left(header) + header.Bounds.Width - 1);
                var laterDialog = OpenDetail(window, table, later);
                Assert.Same(later, vm.DetailFinding);
                Assert.Same(later, service.Reads[1].Finding);
                laterDialog.Close();
                service.Reads[1].Completion.SetResult(null);
                return true;

                double Left(Control control) => Assert.NotNull(control.TranslatePoint(default, scroll)).X;

                void AssertFrozenEdge(bool hasShadow)
                {
                    var metrics = edgeOverlay.GetMetrics();
                    Assert.True(metrics.HasRightEdge);
                    Assert.False(metrics.HasLeftEdge);
                    Assert.Equal(hasShadow, metrics.HasRightShadow);
                    Assert.Equal(hasShadow ? DataGridFrozenEdgeOverlay.ShadowWidth : 0, metrics.RightShadowWidth);
                    var expected = Assert.NotNull(header.TranslatePoint(default, edgeOverlay));
                    Assert.InRange(metrics.RightEdgeX, expected.X - 0.5, expected.X + 0.5);
                }

                void AssertFrozen(XptValidationFinding finding)
                {
                    var cell = FindingCell(table, finding, table.Columns.Count - 1);
                    Assert.InRange(Left(header) + header.Bounds.Width, scroll.Viewport.Width - 1, scroll.Viewport.Width + 1);
                    Assert.InRange(Left(cell), Left(header) - 1, Left(header) + 1);
                    Assert.Equal(header.Bounds.Width, cell.Bounds.Width);
                }
            }
            finally
            {
                window.Close();
                await vm.OnUnloadAsync(default);
            }
        }, CancellationToken.None);

    [Fact]
    public Task FrozenEdgeStopsAtTheLastRowAndKeepsOnlyTheDividerWhenColumnsFit() =>
        headless.Session.Dispatch(() =>
        {
            var view = new XptValidationView();
            var table = Assert.IsType<RecordTable>(view.FindControl<RecordTable>("FindingsTable"));
            var window = new Window { Width = 640, Height = 440, Content = view };
            try
            {
                window.Show();
                Layout(window);
                var edgeOverlay = Assert.Single(table.GetVisualDescendants().OfType<DataGridFrozenEdgeOverlay>());
                var header = ColumnHeader(table, table.Columns[^1]);
                var emptyEdge = edgeOverlay.GetMetrics();
                Assert.True(emptyEdge.HasRightShadow);
                Assert.Equal(header.Bounds.Height, emptyEdge.ContentBottom, precision: 0);

                var finding = RowFinding("ts.xpt", 1);
                table.SourceItems = new[] { finding };
                Layout(window);
                var cell = FindingCell(table, finding, table.Columns.Count - 1);
                var rowEnd = Assert.NotNull(cell.TranslatePoint(new Point(0, cell.Bounds.Height), edgeOverlay)).Y;
                var edge = edgeOverlay.GetMetrics();
                Assert.True(edge.HasRightShadow);
                Assert.Equal(rowEnd, edge.ContentBottom, precision: 0);
                Assert.True(edge.ContentBottom < edgeOverlay.Bounds.Height);

                window.Width = 1440;
                Layout(window);
                var fitting = edgeOverlay.GetMetrics();
                Assert.True(fitting.HasRightEdge);
                Assert.False(fitting.HasRightShadow);
                Assert.Equal(0, fitting.RightShadowWidth);
                Assert.Equal(rowEnd, fitting.ContentBottom, precision: 0);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);

    [Fact]
    public Task ValidationTablesShareTheRenderedXptBrowserStyle() =>
        headless.Session.Dispatch(() =>
        {
            using var stream = new MemoryStream();
            using var database = new LiteDatabase(stream);
            var browse = new XptView
            {
                DataContext = new XptViewModel(database, null!, new CurrentProjectService())
                {
                    Columns = ["DOMAIN"], Rows = [new string?[] { "TS" }]
                }
            };
            var validation = new XptValidationView();
            var source = Assert.IsType<RecordTable>(browse.FindControl<RecordTable>("DataTable"));
            var findings = Assert.IsType<RecordTable>(validation.FindControl<RecordTable>("FindingsTable"));
            findings.SourceItems = new[] { RowFinding("ts.xpt", 1) };
            var record = Assert.IsType<RecordTable>(XptValidationView.RecordTableTemplate.Build(new XptValidationCell[]
                { new("DOMAIN", "TS", false) }));
            var views = new Grid { RowDefinitions = new RowDefinitions("180,*,105"), Children = { browse, validation, record } };
            Grid.SetRow(validation, 1);
            Grid.SetRow(record, 2);
            var window = new Window { Width = 1050, Height = 690, Content = views };
            try
            {
                window.Show();
                Layout(window);
                Assert.Empty(source.GetVisualDescendants().OfType<DataGridFrozenEdgeOverlay>());
                Assert.Empty(record.GetVisualDescendants().OfType<DataGridFrozenEdgeOverlay>());
                var sourceFrame = Frame(source);
                Assert.Same(ThemeBrushes.Surface, sourceFrame.Background);
                Assert.Same(ThemeBrushes.Border, sourceFrame.BorderBrush);
                Assert.Equal(new Thickness(DataGridHairline.GetThickness(sourceFrame)), sourceFrame.BorderThickness);
                Assert.Equal(new CornerRadius(4), sourceFrame.CornerRadius);
                var sourceColumn = Assert.Single(source.Columns);
                var sourceHeader = ColumnHeader(source, sourceColumn);
                var sourceLabel = HeaderText(sourceHeader);
                var sourceCell = Assert.Single(source.GetVisualDescendants().OfType<TableViewCell>());
                var sourceText = Assert.Single(sourceCell.GetVisualDescendants().OfType<TextBlock>());
                Assert.Single(sourceHeader.GetVisualDescendants().OfType<FilterGeometryIcon>());

                foreach (var (table, column) in new[] { (findings, findings.Columns[1]), (record, record.Columns[0]) })
                {
                    var frame = Frame(table);
                    Assert.Same(sourceFrame.Background, frame.Background);
                    Assert.Same(sourceFrame.BorderBrush, frame.BorderBrush);
                    Assert.Equal(sourceFrame.BorderThickness, frame.BorderThickness);
                    Assert.Equal(sourceFrame.CornerRadius, frame.CornerRadius);
                    Assert.Equal(sourceFrame.Padding, frame.Padding);
                    Assert.Equal(SelectionMode.Single, table.SelectionMode);
                    Assert.True(table.CanUserResizeColumns);
                    if (table == findings)
                    {
                        Assert.Equal(table.Columns.Count - 1, table.GetVisualDescendants().OfType<FilterGeometryIcon>().Count());
                        Assert.Empty(ColumnHeader(table, table.Columns[^1]).GetVisualDescendants().OfType<FilterGeometryIcon>());
                    }
                    else
                    {
                        Assert.Empty(table.GetVisualDescendants().OfType<FilterGeometryIcon>());
                    }

                    var header = ColumnHeader(table, column);
                    Assert.Same(sourceHeader.Theme, header.Theme);
                    var headerBody = Assert.Single(header.GetVisualDescendants().OfType<TableViewHeader>());
                    var sourceHeaderBody = Assert.Single(sourceHeader.GetVisualDescendants().OfType<TableViewHeader>());
                    Assert.Same(sourceHeaderBody.Background, headerBody.Background);
                    Assert.Same(sourceHeaderBody.BorderBrush, headerBody.BorderBrush);
                    Assert.Equal(sourceHeaderBody.BorderThickness, headerBody.BorderThickness);
                    Assert.Equal(sourceHeaderBody.Padding, headerBody.Padding);
                    Assert.Equal(sourceHeader.Bounds.Height, header.Bounds.Height);
                    AssertTextStyle(sourceLabel, HeaderText(header));

                    var cell = Assert.Single(table.GetVisualDescendants().OfType<TableViewCell>(), cell => cell.Column == column);
                    Assert.Same(sourceCell.Theme, cell.Theme);
                    Assert.Equal(sourceCell.Padding, cell.Padding);
                    Assert.Equal(sourceCell.BorderThickness, cell.BorderThickness);
                    Assert.Same(sourceCell.BorderBrush, cell.BorderBrush);
                    Assert.Equal(sourceCell.MinHeight, cell.MinHeight);
                    AssertTextStyle(sourceText, Assert.Single(cell.GetVisualDescendants().OfType<TextBlock>()));
                }

                foreach (var table in new[] { source, findings, record })
                {
                    var row = Assert.Single(table.GetVisualDescendants().OfType<TableViewRow>());
                    var rowFrame = Assert.IsType<Border>(Assert.Single(row.GetVisualChildren()));
                    Assert.Same(ThemeBrushes.Surface, rowFrame.Background);
                    table.SelectedIndex = 0;
                    Assert.Same(ThemeBrushes.Selected, rowFrame.Background);
                }
            }
            finally
            {
                window.Close();
            }

            static Border Frame(RecordTable table) => Assert.IsType<Border>(Assert.Single(table.GetVisualChildren()));

            static void AssertTextStyle(TextBlock expected, TextBlock actual)
            {
                Assert.Equal(expected.FontSize, actual.FontSize);
                Assert.Equal(expected.FontWeight, actual.FontWeight);
                Assert.Same(expected.Foreground, actual.Foreground);
                Assert.Equal(expected.TextTrimming, actual.TextTrimming);
                Assert.Equal(expected.Padding, actual.Padding);
                Assert.Equal(expected.VerticalAlignment, actual.VerticalAlignment);
            }
        }, CancellationToken.None);

    [Fact]
    public Task RecordPreviewHighlightsWholeCellsWithoutHidingRowSelectionOrClippingLongValues() =>
        headless.Session.Dispatch(() =>
        {
            var fullValue = string.Concat(Enumerable.Repeat("Synthetic value ", 12)).TrimEnd();
            var table = Assert.IsType<RecordTable>(XptValidationView.RecordTableTemplate.Build(new XptValidationCell[]
                { new("TSVAL", fullValue, true), new("TSVALNF", null, true), new("TSVALCD", "A", false) }));
            var window = new Window { Width = 440, Height = 390, Content = table };
            try
            {
                window.Show();
                Layout(window);
                var cells = table.GetVisualDescendants().OfType<TableViewCell>().ToArray();
                var longCell = Assert.Single(cells, cell => cell.Column == table.Columns[0]);
                var blankCell = Assert.Single(cells, cell => cell.Column == table.Columns[1]);
                var unrelatedCell = Assert.Single(cells, cell => cell.Column == table.Columns[2]);
                var value = Assert.Single(longCell.GetVisualDescendants().OfType<SelectableTextBlock>());
                Assert.True(value.TextLayout.TextLines.Count > 1);
                value.SelectionStart = 0;
                value.SelectionEnd = fullValue.Length;
                Assert.Equal(fullValue, value.SelectedText);
                Assert.True(value.CanCopy);

                var row = Assert.Single(table.GetVisualDescendants().OfType<TableViewRow>());
                var rowFrame = Assert.IsType<Border>(Assert.Single(row.GetVisualChildren()));
                Assert.Null(value.Background);
                AssertCellFill(longCell, ThemeBrushes.InfoFill);
                AssertCellFill(blankCell, ThemeBrushes.InfoFill);
                AssertCellFill(unrelatedCell, Brushes.Transparent);
                Assert.Equal(longCell.Bounds.Height, blankCell.Bounds.Height);
                table.SelectedIndex = 0;
                Assert.Same(ThemeBrushes.Selected, rowFrame.Background);
                AssertCellFill(longCell, Brushes.Transparent);
                AssertCellFill(blankCell, Brushes.Transparent);
                Assert.Equal(FontWeight.SemiBold, value.FontWeight);
                table.SelectedIndex = -1;
                AssertCellFill(blankCell, ThemeBrushes.InfoFill);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);

    private static void AssertCellFill(TableViewCell cell, IBrush expected)
    {
        Assert.Same(expected, cell.Background);
        var surface = Assert.Single(cell.GetVisualDescendants().OfType<ContentPresenter>(), presenter => presenter.TemplatedParent == cell);
        Assert.Same(expected, surface.Background);
        Assert.Equal(new Rect(cell.Bounds.Size), surface.Bounds);
    }

    private static TableViewColumnHeader ColumnHeader(RecordTable table, Avalonia.Controls.TableViewColumn column) =>
        Assert.Single(table.GetVisualDescendants().OfType<TableViewColumnHeader>(), header => header.Column == column);

    private static TextBlock HeaderText(TableViewColumnHeader header) =>
        Assert.Single(header.GetVisualDescendants().OfType<TextBlock>());

    private static RecordTable AssertRecordTable(ContentControl host, IReadOnlyList<XptValidationCell> expected)
    {
        var table = Assert.Single(host.GetVisualDescendants().OfType<RecordTable>());
        Assert.True(table.IsEffectivelyVisible);
        Assert.Equal(1, table.SourceItemCount);
        Assert.Same(expected, Assert.Single(table.ItemsSource!.Cast<IReadOnlyList<XptValidationCell>>()));
        Assert.Equal(expected.Count, table.Columns.Count);
        var row = Assert.Single(table.GetVisualDescendants().OfType<TableViewRow>());
        var cells = row.GetVisualDescendants().OfType<TableViewCell>().ToArray();
        Assert.Equal(expected.Count, cells.Length);
        for (var index = 0; index < expected.Count; index++)
        {
            var column = table.Columns[index];
            Assert.IsType<Avalonia.Controls.TableViewColumn>(column);
            var header = ColumnHeader(table, column);
            var title = HeaderText(header);
            var headerBody = Assert.Single(header.GetVisualDescendants().OfType<TableViewHeader>());
            Assert.Equal(expected[index].Variable, title.Text);
            Assert.Same(expected[index].IsRelated ? ThemeBrushes.InfoFill : ThemeBrushes.Header, headerBody.Background);
            Assert.Equal(expected[index].IsRelated ? FontWeight.Bold : FontWeight.SemiBold, title.FontWeight);
            var cell = Assert.Single(cells, cell => cell.Column == column);
            var value = Assert.Single(cell.GetVisualDescendants().OfType<SelectableTextBlock>());
            Assert.Equal(expected[index].Value, value.Text);
            Assert.Null(value.Background);
            AssertCellFill(cell, expected[index].IsRelated ? ThemeBrushes.InfoFill : Brushes.Transparent);
            Assert.Equal(expected[index].IsRelated ? FontWeight.SemiBold : FontWeight.Normal, value.FontWeight);
        }
        return table;
    }

    private static void AssertHorizontalScroll(Window window, RecordTable table)
    {
        var details = table.GetVisualAncestors().OfType<ScrollViewer>().First();
        var scroll = Assert.Single(table.GetVisualDescendants().OfType<ScrollViewer>(),
            viewer => viewer.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto);
        Assert.True(details.Viewport.Width > 0);
        Assert.True(table.Bounds.Width <= details.Viewport.Width + 1);
        Assert.True(scroll.Extent.Width > scroll.Viewport.Width);
        var scrollBar = Assert.Single(scroll.GetVisualDescendants().OfType<ScrollBar>(),
            bar => bar.TemplatedParent == scroll && bar.Orientation == Orientation.Horizontal);
        Assert.True(scrollBar.IsEffectivelyVisible);
        Assert.True(scrollBar.Maximum > 0);
        var lastColumn = table.Columns[^1];
        var header = Assert.Single(table.GetVisualDescendants().OfType<TableViewColumnHeader>(), item => item.Column == lastColumn);
        var cell = Assert.Single(table.GetVisualDescendants().OfType<TableViewCell>(), item => item.Column == lastColumn);
        Assert.True(RightEdge(header) > scroll.Viewport.Width);
        scroll.Offset = new Vector(scroll.Extent.Width - scroll.Viewport.Width, 0);
        Layout(window);
        Assert.True(scroll.Offset.X > 0);
        Assert.InRange(RightEdge(header), scroll.Viewport.Width - 1, scroll.Viewport.Width + 1);
        Assert.InRange(RightEdge(cell), scroll.Viewport.Width - 1, scroll.Viewport.Width + 1);

        double RightEdge(Control control) => Assert.NotNull(control.TranslatePoint(new Point(control.Bounds.Width, 0), scroll)).X;
    }

    private static void Layout(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static XptValidationRun Run(params XptValidationFinding[] findings) =>
        new("Test engine", "Test IG", "Define-XML 2.1", "2026-03-27", null, findings);

    private static XptValidationFinding RowFinding(string source, int number) =>
        new(false, source, "TEST-XPT", DiagnosticType.Error, "XPT diagnostic", null, ["DOMAIN"], [],
            new XptPhysicalRecord(ObjectId.NewObjectId(), number));

    [Fact]
    public Task ValuesColumnDisplaysJoinedContextValuesAndSupportsFiltering() =>
        headless.Session.Dispatch(() =>
        {
            var defineMulti = new XptValidationFinding(true, "define.xml", "DD0042", DiagnosticType.Warning,
                "Missing Method reference", null, [],
                [new("Dataset Name", "SE"), new("Variable Name", "SESTDTC")], null);
            var xptPartialNull = new XptValidationFinding(false, "cm.xpt", "SD0031", DiagnosticType.Warning,
                "Partial null context", null, ["CMSTDTC", "CMENDTC", "CMENRTPT"],
                [new("CMSTDTC", null), new("CMENDTC", "2021-01"), new("CMENRTPT", null)],
                new XptPhysicalRecord(ObjectId.NewObjectId(), 5));
            var xptAllNull = new XptValidationFinding(false, "cm.xpt", "SD0022", DiagnosticType.Error,
                "%Variable% value is required", null, ["CMSTDTC"],
                [new("CMSTDTC", null)],
                new XptPhysicalRecord(ObjectId.NewObjectId(), 6));

            Assert.Equal("SE, SESTDTC", defineMulti.ContextValues);
            Assert.Equal(", 2021-01, ", xptPartialNull.ContextValues);
            Assert.Null(xptAllNull.ContextValues);
            Assert.Equal("CMSTDTC value is required", xptAllNull.DisplayMessage);

            var view = new XptValidationView();
            var table = Assert.IsType<RecordTable>(view.FindControl<RecordTable>("FindingsTable"));
            table.SourceItems = new[] { defineMulti, xptPartialNull, xptAllNull };
            var window = new Window { Width = 1440, Height = 440, Content = view };
            try
            {
                window.Show();
                Layout(window);

                AssertFindingCells(table, defineMulti, "define.xml", "Define.xml", "DD0042", "Missing Method reference", null, null, "SE, SESTDTC");
                AssertFindingCells(table, xptPartialNull, "cm.xpt", "XPT", "SD0031", "Partial null context", "5", "CMSTDTC, CMENDTC, CMENRTPT", ", 2021-01, ");
                AssertFindingCells(table, xptAllNull, "cm.xpt", "XPT", "SD0022", "CMSTDTC value is required", "6", "CMSTDTC", null);

                var valuesColumn = Assert.IsType<TableViewColumn>(table.Columns[7]);
                valuesColumn.SetFilter(["SE, SESTDTC"]);
                Layout(window);
                Assert.Same(defineMulti, Assert.Single(table.ItemsSource!.Cast<XptValidationFinding>()));
                valuesColumn.ClearFilter();
                Layout(window);
                Assert.Equal(3, table.ItemsSource!.Cast<XptValidationFinding>().Count());
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);

    public sealed class OtherView : UserControl, IView;

    private sealed class ValidationDatabase : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("patches-validation-store-");
        private readonly string _connectionString;

        public ValidationDatabase(XptValidationSnapshot? versionTwoSnapshot = null)
        {
            _connectionString = $"Data Source={Path.Combine(_directory.FullName, "project.db")};Pooling=False";
            using var legacy = new SqlSugar.SqlSugarClient(new SqlSugar.ConnectionConfig
            {
                DbType = SqlSugar.DbType.Sqlite, ConnectionString = _connectionString, IsAutoCloseConnection = true
            });
            legacy.Ado.ExecuteCommand("""
                CREATE TABLE [Project] ([Id] INTEGER PRIMARY KEY);
                INSERT INTO [Project] VALUES (1), (2);
                PRAGMA user_version = 1;
                """);
            legacy.CodeFirst.InitTables<ProjectConfig>();
            legacy.Ado.ExecuteCommand("CREATE UNIQUE INDEX [IX_ProjectConfig_ProjectId] ON [ProjectConfig] ([ProjectId]);");
            if (versionTwoSnapshot is not null)
            {
                legacy.Ado.ExecuteCommand(XptValidationStore.CreateSchemaSql);
                using var connection = new Microsoft.Data.Sqlite.SqliteConnection(_connectionString);
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "INSERT INTO [XptValidationSnapshot] VALUES (1, 0, @payload); PRAGMA user_version = 2;";
                command.Parameters.AddWithValue("@payload", System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                    versionTwoSnapshot, XptValidationJsonContext.Default.XptValidationSnapshot));
                command.ExecuteNonQuery();
            }
            App.EnsureProjectSchema(legacy);
            Assert.Equal(App.CurrentProjectSchemaVersion, legacy.Ado.GetInt("PRAGMA user_version"));
        }

        public XptValidationStore OpenStore() => new(_connectionString);

        public AotSqlSugarScope OpenProjectScope() => new([
            new ConnectionConfig { ConfigId = "project", DbType = SqlSugar.DbType.Sqlite,
                ConnectionString = _connectionString, IsAutoCloseConnection = true }
        ]);

        public void Execute(string sql)
        {
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection(_connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }

    private sealed class MemoryValidationStore(
        Func<int, CdiscDataType, CancellationToken, Task<XptValidationSnapshot?>>? load = null) : IXptValidationStore
    {
        private readonly Dictionary<(int, CdiscDataType), XptValidationSnapshot> _snapshots = new();

        public Task<XptValidationSnapshot?> LoadAsync(int projectId, CdiscDataType dataType, CancellationToken cancellationToken) =>
            load?.Invoke(projectId, dataType, cancellationToken) ?? Task.FromResult(_snapshots.GetValueOrDefault((projectId, dataType)));

        public Task SaveAsync(int projectId, CdiscDataType dataType, XptValidationSnapshot snapshot, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _snapshots[(projectId, dataType)] = snapshot;
            return Task.CompletedTask;
        }
    }

    private sealed class NoOpProjectConfigService : IProjectConfigService
    {
        public static NoOpProjectConfigService Instance { get; } = new();

        public Task<ProjectConfig> GetByProjectIdAsync(int projectId) => throw new NotSupportedException();
        public Task<ProjectConfigDto> GetDtoByProjectIdAsync(int projectId) => throw new NotSupportedException();
        public Task<ProjectConfigDto> SaveAsync(ProjectConfigDto configDto) => throw new NotSupportedException();

        public Task SaveValidationSettingsAsync(int projectId, XptValidationConfig config, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private sealed class ConfirmedValidationDialog : IDialogHostService
    {
        public static ConfirmedValidationDialog Instance { get; } = new();

        public Task<IDialogResult> ShowDialogAsync(string name, IDialogParameters? parameters, string dialogHostName = "Root") =>
            Task.FromResult<IDialogResult>(new DialogHostResult
            {
                Result = DialogButtonResult.OK,
                Parameters = new DialogParameters { { "Config", parameters!.GetValue<XptValidationSetup>("XptSetup").SuggestedConfig } }
            });
    }

    private sealed class DeferredValidationDialog : IDialogHostService
    {
        public int Shown { get; private set; }
        public TaskCompletionSource<IDialogResult> Completion { get; } = new();

        public Task<IDialogResult> ShowDialogAsync(string name, IDialogParameters? parameters, string dialogHostName = "Root")
        {
            Shown++;
            return Completion.Task;
        }
    }

    private sealed class ControlledValidationService : IXptValidationService
    {
        // Intentionally leave cancellation to the caller so the tests can deliver a stale success.
        public List<(Project Project, CdiscDataType Type, XptValidationConfig Config, CancellationToken Token,
            TaskCompletionSource<XptValidationRun?> Completion)> Runs { get; } = [];
        public List<(Project Project, CdiscDataType Type, CancellationToken Token)> Setups { get; } = [];
        public Func<Project, CdiscDataType, CancellationToken, Task<XptValidationSetup>>? LoadSetup { get; init; }
        public Action<int>? OnStart { get; init; }
        public List<(XptValidationFinding Finding, CancellationToken Token,
            TaskCompletionSource<IReadOnlyList<XptValidationCell>?> Completion)> Reads { get; } = [];

        public Task<XptValidationSetup> GetSetupAsync(Project project, CdiscDataType dataType, CancellationToken cancellationToken)
        {
            Setups.Add((project, dataType, cancellationToken));
            if (LoadSetup is { } load)
                return load(project, dataType, cancellationToken);
            const string fda = "FDA (2508.1)";
            const string nmpa = "NMPA (2508.1)";
            var (ig, olderIg) = dataType == CdiscDataType.Sdtm ? ("SDTM-IG 3.4", "SDTM-IG 3.2") : ("ADaM-IG 1.3", "ADaM-IG 1.2");
            return Task.FromResult(new XptValidationSetup(dataType, new(fda, $"{ig} (FDA)", "2026-09-25"),
                [new(fda, [$"{ig} (FDA)", $"{olderIg} (FDA)"]), new(nmpa, [$"{ig} (NMPA)", $"{olderIg} (NMPA)"])],
                ["2026-09-25", "2026-03-27"]));
        }

        public Task<XptValidationRun?> ValidateAsync(Project project, CdiscDataType dataType, XptValidationConfig config, CancellationToken cancellationToken)
        {
            OnStart?.Invoke(project.Id);
            var completion = new TaskCompletionSource<XptValidationRun?>();
            Runs.Add((project, dataType, config, cancellationToken, completion));
            return completion.Task;
        }

        public Task<IReadOnlyList<XptValidationCell>?> ReadRecordAsync(XptValidationFinding finding, CancellationToken cancellationToken)
        {
            var completion = new TaskCompletionSource<IReadOnlyList<XptValidationCell>?>();
            Reads.Add((finding, cancellationToken, completion));
            return completion.Task;
        }
    }

    [Fact]
    public Task ValidationShowsLoadingToastAndTransitionsToResultToast() =>
        headless.Session.Dispatch(async () =>
        {
            var projects = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
            var service = new ControlledValidationService();
            var messages = new RecordingMessageService();
            var vm = new XptValidationViewModel(projects, service, new MemoryValidationStore(),
                ConfirmedValidationDialog.Instance, NoOpProjectConfigService.Instance, messageService: messages);
            await vm.OnNavigatedToAsync(null!);

            // 1. Success transitions loading toast -> Success toast.
            var runTask = vm.ValidateCommand.ExecuteAsync(null);
            var successHandle = Assert.Single(messages.Loadings);
            Assert.Equal(UiText.Get(UiTextKey.XptValidationRunning), successHandle.LoadingMessage);
            Assert.Null(successHandle.CompletedKind);
            service.Runs[0].Completion.SetResult(Run(RowFinding("ts.xpt", 1)));
            await runTask;
            Assert.Equal("Success", successHandle.CompletedKind);
            Assert.Equal(vm.StatusText, successHandle.CompletedMessage);

            // 2. No files transitions loading toast -> Warning toast.
            var noFilesTask = vm.ValidateCommand.ExecuteAsync(null);
            var noFilesHandle = messages.Loadings[1];
            service.Runs[1].Completion.SetResult(null);
            await noFilesTask;
            Assert.Equal("Warning", noFilesHandle.CompletedKind);

            // 3. Cancellation transitions loading toast -> Info toast.
            var cancelTask = vm.ValidateCommand.ExecuteAsync(null);
            var cancelHandle = messages.Loadings[2];
            vm.CancelValidationCommand.Execute(null);
            service.Runs[2].Completion.SetResult(Run());
            await cancelTask;
            Assert.Equal("Info", cancelHandle.CompletedKind);
            Assert.Equal(UiText.Get(UiTextKey.XptValidationCancelled), cancelHandle.CompletedMessage);

            // 4. Error transitions loading toast -> Error toast.
            var errorTask = vm.ValidateCommand.ExecuteAsync(null);
            var errorHandle = messages.Loadings[3];
            service.Runs[3].Completion.SetException(new InvalidOperationException("boom"));
            await errorTask;
            Assert.Equal("Error", errorHandle.CompletedKind);
            Assert.Contains("boom", errorHandle.CompletedMessage);

            await vm.OnUnloadAsync(CancellationToken.None);
        }, CancellationToken.None);

    private sealed class RecordingMessageService : IMessageService
    {
        public List<RecordingLoadingHandle> Loadings { get; } = [];
        public List<(string Kind, string Text)> Messages { get; } = [];

        public void Info(string message, Action? onClose = null) => Messages.Add(("Info", message));
        public void Success(string message, Action? onClose = null) => Messages.Add(("Success", message));
        public void Warning(string message, Action? onClose = null) => Messages.Add(("Warning", message));
        public void Error(string message, Action? onClose = null) => Messages.Add(("Error", message));

        public ILoadingMessageHandle Loading(string message, Action? onClose = null, TimeSpan? expiration = null)
        {
            var handle = new RecordingLoadingHandle(message);
            Loadings.Add(handle);
            return handle;
        }
    }

    private sealed class RecordingLoadingHandle(string loadingMessage) : ILoadingMessageHandle
    {
        public string LoadingMessage { get; } = loadingMessage;
        public string? CompletedKind { get; private set; }
        public string? CompletedMessage { get; private set; }
        public bool Closed { get; private set; }

        public void Success(string message, Action? onClose = null) => Complete("Success", message);
        public void Info(string message, Action? onClose = null) => Complete("Info", message);
        public void Warning(string message, Action? onClose = null) => Complete("Warning", message);
        public void Error(string message, Action? onClose = null) => Complete("Error", message);
        public void Close(Action? onClose = null) { if (CompletedKind is null) Closed = true; }
        public void Dispose() => Close();

        private void Complete(string kind, string message)
        {
            if (CompletedKind is not null || Closed)
                return;
            CompletedKind = kind;
            CompletedMessage = message;
        }
    }
}

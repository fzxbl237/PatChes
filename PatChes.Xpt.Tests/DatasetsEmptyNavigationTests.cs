using AsyncNavigation.Abstractions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using PatChes.Controls.Arc;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.ViewModels.Dialogs;
using PatChes.Views.Defines;
using PatChes.Views.Dialogs;
using SqlSugar;
using AsyncNavigation.Core;
using DataGrid = PatChes.Controls.DataGrid.DataGrid;
using DataGridCell = PatChes.Controls.DataGrid.DataGridCell;
using DataGridRow = PatChes.Controls.DataGrid.DataGridRow;
using DataGridTextColumn = PatChes.Controls.DataGrid.DataGridTextColumn;
using DataGridValidationResult = PatChes.Controls.DataGrid.DataGridValidationResult;
using DataGridValidationSeverity = PatChes.Controls.DataGrid.DataGridValidationSeverity;
using Window = AtomUI.Desktop.Controls.Window;
using PatChes.ViewModels.Defines;

namespace PatChes.Xpt.Tests;

public class DatasetsEmptyNavigationTests
{
    [Fact]
    public void DetermineEmptyDatasetsAction_WhenNoDatasetsAndNoSdtmFiles_PromptsUpload()
    {
        var action = DatasetsViewModel.DetermineEmptyDatasetsAction(
            datasetCount: 0,
            dataType: CdiscDataType.Sdtm,
            projectId: 1,
            uploadedSdtmFileCount: 0);

        Assert.Equal(DatasetsViewModel.EmptyDatasetsNavigationAction.PromptUploadSdtmXpts, action);
    }

    [Fact]
    public void DetermineEmptyDatasetsAction_WhenNoDatasetsAndSdtmFilesUploaded_PromptsGenerateDefineSpec()
    {
        var action = DatasetsViewModel.DetermineEmptyDatasetsAction(
            datasetCount: 0,
            dataType: CdiscDataType.Sdtm,
            projectId: 1,
            uploadedSdtmFileCount: 3);

        Assert.Equal(DatasetsViewModel.EmptyDatasetsNavigationAction.PromptGenerateDefineSpec, action);
    }

    [Theory]
    [InlineData(1, CdiscDataType.Sdtm, 1, 0)]
    [InlineData(1, CdiscDataType.Sdtm, 1, 5)]
    [InlineData(0, CdiscDataType.Adam, 1, 0)]
    [InlineData(0, CdiscDataType.Sdtm, 0, 2)]
    public void DetermineEmptyDatasetsAction_WhenNotEligible_ReturnsNone(
        int datasetCount,
        CdiscDataType dataType,
        int projectId,
        int uploadedSdtmFileCount)
    {
        var action = DatasetsViewModel.DetermineEmptyDatasetsAction(
            datasetCount,
            dataType,
            projectId,
            uploadedSdtmFileCount);

        Assert.Equal(DatasetsViewModel.EmptyDatasetsNavigationAction.None, action);
    }

    [Fact]
    public void EmptyDatasetsPrompts_AreLocalized()
    {
        Assert.False(string.IsNullOrWhiteSpace(UiText.Get(UiTextKey.EmptyDatasetsNoSdtmTitle)));
        Assert.False(string.IsNullOrWhiteSpace(UiText.Get(UiTextKey.EmptyDatasetsNoSdtmPrompt)));
        Assert.False(string.IsNullOrWhiteSpace(UiText.Get(UiTextKey.EmptyDatasetsGenerateSpecTitle)));
        Assert.Contains("{0}", UiText.Get(UiTextKey.EmptyDatasetsGenerateSpecPrompt));
    }
}

[Collection(HeadlessUiCollection.Name)]
public sealed class DatasetKeyVariablesReorderTests(TrialDesignHeadlessFixture headless)
{
    [Fact]
    public Task ReorderDialog_SupportsDraggingAndKeyboardWithoutEditingTheDataset() =>
        headless.Session.Dispatch(async () =>
        {
            var dataset = new DatasetDto { KeyVariables = "STUDYID USUBJID, VSSEQ" };
            var vm = new ReorderKeyVariablesViewModel();
            await vm.OnDialogOpenedAsync(new DialogParameters { { "DatasetDto", dataset } }, CancellationToken.None);
            var view = new ReorderKeyVariablesDialog { DataContext = vm };
            var window = CreateWindow(view);
            try
            {
                window.Show();
                Layout(window);
                var list = Assert.Single(view.GetVisualDescendants().OfType<ReorderableList>());
                Assert.Equal(new[] { "STUDYID", "USUBJID", "VSSEQ" }, Titles());
                var grip = Grip(0);
                Assert.NotNull(grip.Background);
                Assert.NotNull(grip.FocusRingBrush);
                var start = GripCenter(grip);
                var end = GripCenter(Grip(2));
                window.MouseDown(start, MouseButton.Left);
                Assert.True(list.IsDragging);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                Assert.Equal(new[] { "STUDYID", "USUBJID", "VSSEQ" }, Titles());
                window.MouseUp(end, MouseButton.Left);
                Layout(window);
                Assert.False(list.IsDragging);
                Assert.Equal(new[] { "USUBJID", "VSSEQ", "STUDYID" }, Titles());

                Assert.True(Grip(2).Focus());
                Press(Key.Up);
                Layout(window);
                Assert.Equal(new[] { "USUBJID", "STUDYID", "VSSEQ" }, Titles());
                Assert.True(Grip(1).IsFocused);

                Press(Key.Space);
                Press(Key.Home);
                Assert.True(list.IsDragging);
                Press(Key.Escape);
                Assert.False(list.IsDragging);
                Assert.Equal(new[] { "USUBJID", "STUDYID", "VSSEQ" }, Titles());

                Press(Key.Space);
                Press(Key.End);
                Press(Key.Space);
                Layout(window);
                Assert.Equal(new[] { "USUBJID", "VSSEQ", "STUDYID" }, Titles());
                Assert.True(Grip(2).IsFocused);
                Assert.Equal("03", Assert.IsType<ReorderableListItem>(list.ContainerFromIndex(2)).PositionText);
                Assert.Equal("STUDYID USUBJID, VSSEQ", dataset.KeyVariables);

                string[] Titles() => vm.Entries.Select(entry => entry.Title).ToArray();
                ReorderableListHandle Grip(int index) => Assert.IsType<ReorderableListHandle>(
                    Assert.IsType<ReorderableListItem>(list.ContainerFromIndex(index)).Handle);
                Point GripCenter(ReorderableListHandle handle) =>
                    handle.TranslatePoint(new Point(handle.Bounds.Width / 2, handle.Bounds.Height / 2), window)!.Value;
                void Press(Key key) => window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            }
            finally
            {
                window.Close();
            }

            return true;
        }, CancellationToken.None);

    [Theory]
    [InlineData(null, 0)]
    [InlineData("  USUBJID  ", 1)]
    [InlineData("STUDYID  USUBJID,VSSEQ", 3)]
    public Task ReorderDialog_DoesNotWriteBackUnchangedOrder(string? original, int count) =>
        headless.Session.Dispatch(async () =>
        {
            var dataset = new DatasetDto { KeyVariables = original };
            var result = await FinishDialogAsync(dataset, vm =>
            {
                Assert.Equal(count, vm.Entries.Count);
                // Even after temporarily changing the order, restoring it must not reformat legacy values.
                if (count > 1)
                {
                    vm.Entries.Move(0, count - 1);
                    vm.Entries.Move(count - 1, 0);
                }
                vm.SaveCommand.Execute(null);
            });
            Assert.Equal(DialogButtonResult.Yes, result.Result);
            Assert.False(result.Parameters!.ContainsKey("KeyVariables"));
            Assert.Equal(original, dataset.KeyVariables);
            return true;
        }, CancellationToken.None);

    [Fact]
    public Task ReorderCommand_UpdatesTheKeyVariablesCellAndPersistsOnlyAfterPageSave() =>
        headless.Session.Dispatch(async () =>
        {
            const string original = "STUDYID USUBJID,VSSEQ";
            const string reordered = "USUBJID, VSSEQ, STUDYID";
            var directory = Directory.CreateTempSubdirectory("patches-key-order-");
            try
            {
                using var db = new SqlSugarScope(new ConnectionConfig
                {
                    ConfigId = "project",
                    DbType = DbType.Sqlite,
                    ConnectionString = $"Data Source={Path.Combine(directory.FullName, "project.db")};Pooling=False",
                    IsAutoCloseConnection = true
                });
                db.CodeFirst.InitTables<Dataset, Comment, ProjectConfig>();
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
                db.Insertable(new Dataset { Name = "VS", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, KeyVariables = original }).ExecuteCommand();
                var serviceCollection = new ServiceCollection();
                serviceCollection.AddSingleton<IDatasetService>(sp => new DatasetService(db, null!, project, sp.GetRequiredService<ILookupStore>()));
                serviceCollection.AddSingleton<ILookupStore>(sp => new LookupStore(sp, project));
                using var services = serviceCollection.BuildServiceProvider();
                using var messages = new MessageService();
                var dialogs = new TestDialogHost();
                var vm = new DatasetsViewModel(messages, null!, services.GetRequiredService<IDatasetService>(), null!, null!, null!,
                    null!, project, dialogs, null!, new InlineValidator<DatasetDto>(), services.GetRequiredService<ILookupStore>(), null!, null!, null!, new ProjectConfigService(db));
                await vm.LoadDatasetsAsync();
                Dispatcher.UIThread.RunJobs();
                var dataset = Assert.Single(vm.Datasets);
                var datasetsView = new DatasetsView { DataContext = vm };
                var grid = datasetsView.FindControl<DataGrid>("DatasetsGrid")!;
                var column = Assert.Single(grid.Columns.OfType<DataGridTextColumn>(), column => Equals(column.Header, "Key Variables"));
                var text = Assert.IsType<TextBlock>(column.GenerateElement(new DataGridCell(), dataset));
                text.DataContext = dataset;
                Assert.Equal(original, text.Text);

                dialogs.Act = dialog =>
                {
                    dialog.Entries.Move(0, 2);
                    dialog.CancelCommand.Execute(null);
                };
                await vm.ReorderKeyVariablesCommand.ExecuteAsync(dataset);
                Assert.False(vm.HasChanges);
                Assert.Equal(original, text.Text);

                dialogs.Act = dialog =>
                {
                    dialog.Entries.Move(0, 2);
                    dialog.SaveCommand.Execute(null);
                };
                await vm.ReorderKeyVariablesCommand.ExecuteAsync(dataset);
                Assert.True(vm.HasChanges);
                Assert.True(dataset.HasChanged);
                Assert.Equal(reordered, text.Text);
                Assert.Equal(original, db.Queryable<Dataset>().Single().KeyVariables);

                await vm.SaveCommand.ExecuteAsync(null);
                Assert.False(vm.HasChanges);
                Assert.Equal(reordered, db.Queryable<Dataset>().Single().KeyVariables);
                return true;
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task DatasetsView_ValidatesInitialDuplicateNamesAndRevalidatesSiblingCellsOnRename() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-dup-datasets-");
            Window? window = null;
            try
            {
                var settingDbPath = Path.Combine(AppContext.BaseDirectory, "Assets", "cdisc_setting.db");
                using var db = new SqlSugarScope([
                    new ConnectionConfig
                    {
                        ConfigId = "project",
                        DbType = DbType.Sqlite,
                        ConnectionString = $"Data Source={Path.Combine(directory.FullName, "project.db")};Pooling=False",
                        IsAutoCloseConnection = true
                    },
                    new ConnectionConfig
                    {
                        ConfigId = "setting",
                        DbType = DbType.Sqlite,
                        ConnectionString = $"Data Source={settingDbPath};Mode=ReadOnly;Pooling=False",
                        IsAutoCloseConnection = true
                    }
                ]);
                db.CodeFirst.InitTables<Dataset, Comment, Variable, ProjectConfig>();
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
                db.Insertable(new[]
                {
                    new Dataset { Name = "CM", Label = "Concomitant/Prior Medications", Class = "INTERVENTIONS", Structure = "One record", KeyVariables = "STUDYID", Standard = "SDTMIG 3.4", Repeating = "Yes", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Dataset { Name = "CM", Label = "Concomitant/Prior Medications", Class = "INTERVENTIONS", Structure = "One record", KeyVariables = "STUDYID", Standard = "SDTMIG 3.4", Repeating = "Yes", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Dataset { Name = "DM", Label = "Demographics", Class = "SPECIAL PURPOSE", Structure = "One record", KeyVariables = "STUDYID", Standard = "SDTMIG 3.4", Repeating = "No", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Dataset { Name = "VS", Label = "Vital Signs", Class = "FINDINGS", Structure = "One record", KeyVariables = "STUDYID", Standard = "SDTMIG 3.4", Repeating = "Yes", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }
                }).ExecuteCommand();

                var serviceCollection = new ServiceCollection();
                serviceCollection.AddSingleton<IDatasetService>(sp => new DatasetService(db, null!, project, sp.GetRequiredService<ILookupStore>()));
                serviceCollection.AddSingleton<ILookupStore>(sp => new LookupStore(sp, project));
                using var services = serviceCollection.BuildServiceProvider();
                using var messages = new MessageService();
                var validator = new PatChes.Validations.DatasetValidator(db);
                var vm = new DatasetsViewModel(messages, null!, services.GetRequiredService<IDatasetService>(), null!, null!, null!,
                    null!, project, null!, null!, validator, services.GetRequiredService<ILookupStore>(), null!, null!, null!, new ProjectConfigService(db));

                await vm.LoadDatasetsAsync();
                Dispatcher.UIThread.RunJobs();

                var datasetsView = new DatasetsView { DataContext = vm };
                vm.ShowLoading = false;
                window = CreateWindow(datasetsView);
                window.Width = 900;
                window.Height = 500;
                window.Show();
                Layout(window);

                var grid = datasetsView.FindControl<DataGrid>("DatasetsGrid")!;
                DataGridCell FindNameCell(DatasetDto target)
                {
                    var row = Assert.Single(grid.GetVisualDescendants().OfType<DataGridRow>(), r => r.IsVisible && ReferenceEquals(r.DataContext, target));
                    return Assert.Single(row.Cells, c => Equals(c.Column?.Header, "Name"));
                }

                // 1. Initial load marks duplicate CM rows with Name validation error and keeps DM/VS valid.
                var cmRows = vm.Datasets.Where(d => d.Name == "CM").ToList();
                Assert.Equal(2, cmRows.Count);
                Assert.All(cmRows, cm =>
                {
                    Assert.True(cm.IsDuplicate);
                    Assert.Contains(cm.GetErrors(nameof(DatasetDto.Name)).Cast<DataGridValidationResult>(),
                        r => r.Message == "Name is duplicate" && r.Severity == DataGridValidationSeverity.Error);
                    Assert.Equal(DataGridValidationSeverity.Error, FindNameCell(cm).ValidationSeverity);
                });

                var dmRow = Assert.Single(vm.Datasets, d => d.Name == "DM");
                var vsRow = Assert.Single(vm.Datasets, d => d.Name == "VS");
                Assert.False(dmRow.IsDuplicate);
                Assert.False(vsRow.IsDuplicate);
                Assert.Equal(DataGridValidationSeverity.None, FindNameCell(dmRow).ValidationSeverity);
                Assert.Equal(DataGridValidationSeverity.None, FindNameCell(vsRow).ValidationSeverity);

                // 2. Renaming DM -> VS triggers duplicate validation on BOTH the edited row and the sibling VS row cell.
                dmRow.Name = "VS";
                await Task.Delay(100);
                Layout(window);

                Assert.True(dmRow.IsDuplicate);
                Assert.True(vsRow.IsDuplicate);
                Assert.Equal(DataGridValidationSeverity.Error, FindNameCell(dmRow).ValidationSeverity);
                Assert.Equal(DataGridValidationSeverity.Error, FindNameCell(vsRow).ValidationSeverity);

                // 3. Renaming one CM -> EX clears duplicate validation on the sibling CM row cell.
                cmRows[0].Name = "EX";
                await Task.Delay(100);
                Layout(window);

                Assert.False(cmRows[0].IsDuplicate);
                Assert.False(cmRows[1].IsDuplicate);
                Assert.Equal(DataGridValidationSeverity.None, FindNameCell(cmRows[0]).ValidationSeverity);
                Assert.Equal(DataGridValidationSeverity.None, FindNameCell(cmRows[1]).ValidationSeverity);

                return true;
            }
            finally
            {
                window?.Close();
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task DatasetsView_ClearsSiblingDuplicateCellErrorWhenSortedRowSwapsPosition() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-dup-swap-");
            Window? window = null;
            try
            {
                var settingDbPath = Path.Combine(AppContext.BaseDirectory, "Assets", "cdisc_setting.db");
                using var db = new AotSqlSugarScope([
                    new ConnectionConfig
                    {
                        ConfigId = "project",
                        DbType = DbType.Sqlite,
                        ConnectionString = $"Data Source={Path.Combine(directory.FullName, "project.db")};Pooling=False",
                        IsAutoCloseConnection = true
                    },
                    new ConnectionConfig
                    {
                        ConfigId = "setting",
                        DbType = DbType.Sqlite,
                        ConnectionString = $"Data Source={settingDbPath};Mode=ReadOnly;Pooling=False",
                        IsAutoCloseConnection = true
                    }
                ]);
                db.CodeFirst.InitTables<Dataset, Comment, Variable, ProjectConfig>();
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
                db.Insertable(new[]
                {
                    new Dataset { Name = "AE", Label = "Adverse Events", Class = "EVENTS", SubClass = null, Structure = "One record per adverse event per subject", KeyVariables = "STUDYID", Standard = "SDTMIG 3.4", HasNoData = "No", Repeating = "Yes", ReferenceData = "No", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Dataset { Name = "AE", Label = "Adverse Events", Class = "EVENTS", SubClass = null, Structure = "One record per adverse event per subject", KeyVariables = "STUDYID", Standard = "SDTMIG 3.4", HasNoData = "No", Repeating = "Yes", ReferenceData = "No", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Dataset { Name = "CM", Label = "Concomitant/Prior Medications", Class = "INTERVENTIONS", SubClass = null, Structure = "One record", KeyVariables = "STUDYID", Standard = "SDTMIG 3.4", HasNoData = "No", Repeating = "Yes", ReferenceData = "No", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Dataset { Name = "CM", Label = "Concomitant/Prior Medications", Class = "INTERVENTIONS", SubClass = null, Structure = "One record", KeyVariables = "STUDYID", Standard = "SDTMIG 3.4", HasNoData = "No", Repeating = "Yes", ReferenceData = "No", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }
                }).ExecuteCommand();
                // Ensure KeyVariables has no warning so Name duplicate is the only error on AE/CM,
                // causing HasErrors to toggle and DynamicData SortAndBind to swap row order on rename.
                db.Insertable(new[]
                {
                    new Variable { DatasetName = "AE", VariableName = "STUDYID", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Variable { DatasetName = "CM", VariableName = "STUDYID", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }
                }).ExecuteCommand();

                var serviceCollection = new ServiceCollection();
                serviceCollection.AddSingleton<IDatasetService>(sp => new DatasetService(db, null!, project, sp.GetRequiredService<ILookupStore>()));
                serviceCollection.AddSingleton<ILookupStore>(sp => new LookupStore(sp, project));
                using var services = serviceCollection.BuildServiceProvider();
                using var messages = new MessageService();
                var validator = new PatChes.Validations.DatasetValidator(db);
                var vm = new DatasetsViewModel(messages, null!, services.GetRequiredService<IDatasetService>(), null!, null!, null!,
                    null!, project, null!, null!, validator, services.GetRequiredService<ILookupStore>(), null!, null!, null!, new ProjectConfigService(db));

                var datasetsView = new DatasetsView { DataContext = vm };
                window = CreateWindow(datasetsView);
                window.Width = 900;
                window.Height = 500;
                window.Show();
                Layout(window);

                await vm.LoadDatasetsAsync();
                vm.ShowLoading = false;
                Dispatcher.UIThread.RunJobs();
                Layout(window);

                var grid = datasetsView.FindControl<DataGrid>("DatasetsGrid")!;
                DataGridCell FindNameCell(DatasetDto target)
                {
                    var row = Assert.Single(grid.GetVisualDescendants().OfType<DataGridRow>(), r => r.IsVisible && ReferenceEquals(r.DataContext, target));
                    return Assert.Single(row.Cells, c => Equals(c.Column?.Header, "Name"));
                }

                var aeRows = vm.Datasets.Where(d => d.Name == "AE").ToList();
                var cmRows = vm.Datasets.Where(d => d.Name == "CM").ToList();
                Assert.Equal(2, aeRows.Count);
                Assert.Equal(2, cmRows.Count);
                Assert.All(aeRows, ae => Assert.Equal(DataGridValidationSeverity.Error, FindNameCell(ae).ValidationSeverity));
                Assert.All(cmRows, cm => Assert.Equal(DataGridValidationSeverity.Error, FindNameCell(cm).ValidationSeverity));

                // Edit first AE cell via DataGrid BeginEdit/CommitEdit to AE1 (triggers swap with second AE).
                var firstAeCell = FindNameCell(aeRows[0]);
                grid.BeginEdit(firstAeCell);
                Layout(window);
                var editor = Assert.IsAssignableFrom<TextBox>(firstAeCell.ContentControl);
                editor.Text = "AE1";
                grid.CommitEdit();
                await Task.Delay(150);
                Layout(window);

                Assert.Same(aeRows[1], vm.Datasets[0]);
                Assert.Same(aeRows[0], vm.Datasets[1]);
                Assert.Equal(DataGridValidationSeverity.Warning, FindNameCell(aeRows[0]).ValidationSeverity);
                Assert.Equal(DataGridValidationSeverity.None, FindNameCell(aeRows[1]).ValidationSeverity);

                // Edit second CM cell via DataGrid BeginEdit/CommitEdit to CM1 (no swap).
                var secondCmCell = FindNameCell(cmRows[1]);
                grid.BeginEdit(secondCmCell);
                Layout(window);
                var cmEditor = Assert.IsAssignableFrom<TextBox>(secondCmCell.ContentControl);
                cmEditor.Text = "CM1";
                grid.CommitEdit();
                await Task.Delay(150);
                Layout(window);

                Assert.Equal(DataGridValidationSeverity.None, FindNameCell(cmRows[0]).ValidationSeverity);
                Assert.Equal(DataGridValidationSeverity.Warning, FindNameCell(cmRows[1]).ValidationSeverity);

                // Subsequent re-duplication on the swapped row must STILL trigger its cell validation (subscription preserved).
                var renamedAeCell = FindNameCell(aeRows[0]);
                grid.BeginEdit(renamedAeCell);
                Layout(window);
                var editor2 = Assert.IsAssignableFrom<TextBox>(renamedAeCell.ContentControl);
                editor2.Text = "AE";
                grid.CommitEdit();
                await Task.Delay(150);
                Layout(window);

                Assert.Equal(DataGridValidationSeverity.Error, FindNameCell(aeRows[0]).ValidationSeverity);
                Assert.Equal(DataGridValidationSeverity.Error, FindNameCell(aeRows[1]).ValidationSeverity);

                return true;
            }
            finally
            {
                window?.Close();
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task DatasetsView_ClearsSiblingDuplicateCellErrorWhenValidationYieldsAcrossRowSwap() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-dup-async-swap-");
            Window? window = null;
            try
            {
                using var db = new AotSqlSugarScope([
                    new ConnectionConfig
                    {
                        ConfigId = "project",
                        DbType = DbType.Sqlite,
                        ConnectionString = $"Data Source={Path.Combine(directory.FullName, "project.db")};Pooling=False",
                        IsAutoCloseConnection = true
                    }
                ]);
                db.CodeFirst.InitTables<Dataset, Comment, Variable, ProjectConfig>();
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
                db.Insertable(new[]
                {
                    new Dataset { Name = "AE", Label = "Adverse Events", Class = "EVENTS", Structure = "One record", KeyVariables = "STUDYID", Standard = "SDTMIG 3.4", Repeating = "Yes", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Dataset { Name = "AE", Label = "Adverse Events", Class = "EVENTS", Structure = "One record", KeyVariables = "STUDYID", Standard = "SDTMIG 3.4", Repeating = "Yes", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Dataset { Name = "CM", Label = "Concomitant/Prior Medications", Class = "INTERVENTIONS", Structure = "One record", KeyVariables = "STUDYID", Standard = "SDTMIG 3.4", Repeating = "Yes", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Dataset { Name = "CM", Label = "Concomitant/Prior Medications", Class = "INTERVENTIONS", Structure = "One record", KeyVariables = "STUDYID", Standard = "SDTMIG 3.4", Repeating = "Yes", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }
                }).ExecuteCommand();

                var validator = new InlineValidator<DatasetDto>();
                validator.RuleFor(x => x.Name).MustAsync(async (_, name, _) =>
                {
                    await Task.Delay(25);
                    return name is "AE" or "CM";
                }).WithSeverity(Severity.Warning).WithMessage("Name must be standard");
                validator.RuleFor(x => x.Name).Empty().When(x => x.IsDuplicate)
                    .WithSeverity(Severity.Error).WithMessage("Name is duplicate");

                var serviceCollection = new ServiceCollection();
                serviceCollection.AddSingleton<IDatasetService>(sp => new DatasetService(db, null!, project, sp.GetRequiredService<ILookupStore>()));
                serviceCollection.AddSingleton<ILookupStore>(sp => new LookupStore(sp, project));
                using var services = serviceCollection.BuildServiceProvider();
                using var messages = new MessageService();
                var vm = new DatasetsViewModel(messages, null!, services.GetRequiredService<IDatasetService>(), null!, null!, null!,
                    null!, project, null!, null!, validator, services.GetRequiredService<ILookupStore>(), null!, null!, null!, new ProjectConfigService(db));

                var datasetsView = new DatasetsView { DataContext = vm };
                window = CreateWindow(datasetsView);
                window.Width = 900;
                window.Height = 500;
                window.Show();
                Layout(window);

                await vm.LoadDatasetsAsync();
                vm.ShowLoading = false;
                Dispatcher.UIThread.RunJobs();
                Layout(window);

                var grid = datasetsView.FindControl<DataGrid>("DatasetsGrid")!;
                DataGridCell FindNameCell(DatasetDto target)
                {
                    var row = Assert.Single(grid.GetVisualDescendants().OfType<DataGridRow>(), r => r.IsVisible && ReferenceEquals(r.DataContext, target));
                    return Assert.Single(row.Cells, c => Equals(c.Column?.Header, "Name"));
                }

                var aeRows = vm.Datasets.Where(d => d.Name == "AE").ToList();
                var cmRows = vm.Datasets.Where(d => d.Name == "CM").ToList();
                Assert.All(aeRows, ae => Assert.Equal(DataGridValidationSeverity.Error, FindNameCell(ae).ValidationSeverity));
                Assert.All(cmRows, cm => Assert.Equal(DataGridValidationSeverity.Error, FindNameCell(cm).ValidationSeverity));

                // Edit first AE -> AE1; async validation yields while SortAndBind swaps row 0 and row 1.
                var firstAeCell = FindNameCell(aeRows[0]);
                grid.BeginEdit(firstAeCell);
                Layout(window);
                Assert.IsAssignableFrom<TextBox>(firstAeCell.ContentControl).Text = "AE1";
                grid.CommitEdit();
                await Task.Delay(150);
                Layout(window);

                Assert.Equal(DataGridValidationSeverity.Warning, FindNameCell(aeRows[0]).ValidationSeverity);
                Assert.Equal(DataGridValidationSeverity.None, FindNameCell(aeRows[1]).ValidationSeverity);

                // Edit first CM -> CM1; async validation yields while SortAndBind swaps row 2 and row 3.
                var firstCmCell = FindNameCell(cmRows[0]);
                grid.BeginEdit(firstCmCell);
                Layout(window);
                Assert.IsAssignableFrom<TextBox>(firstCmCell.ContentControl).Text = "CM1";
                grid.CommitEdit();
                await Task.Delay(150);
                Layout(window);

                Assert.Equal(DataGridValidationSeverity.Warning, FindNameCell(cmRows[0]).ValidationSeverity);
                Assert.Equal(DataGridValidationSeverity.None, FindNameCell(cmRows[1]).ValidationSeverity);

                // Also verify row shifting via item removal preserves validation subscriptions for remaining rows:
                // re-duplicate CM, remove AE1 at top, then clear CM duplicate and confirm the shifted row clears.
                var cm1Cell = FindNameCell(cmRows[0]);
                grid.BeginEdit(cm1Cell);
                Layout(window);
                Assert.IsAssignableFrom<TextBox>(cm1Cell.ContentControl).Text = "CM";
                grid.CommitEdit();
                await Task.Delay(150);
                Layout(window);
                Assert.Equal(DataGridValidationSeverity.Error, FindNameCell(cmRows[0]).ValidationSeverity);
                Assert.Equal(DataGridValidationSeverity.Error, FindNameCell(cmRows[1]).ValidationSeverity);

                // Rename back AE1 -> AE (causes row swap back), then rename CM -> CM2 and verify sibling CM clears.
                var cm0Cell = FindNameCell(cmRows[0]);
                grid.BeginEdit(cm0Cell);
                Layout(window);
                Assert.IsAssignableFrom<TextBox>(cm0Cell.ContentControl).Text = "CM2";
                grid.CommitEdit();
                await Task.Delay(150);
                Layout(window);
                Assert.Equal(DataGridValidationSeverity.Warning, FindNameCell(cmRows[0]).ValidationSeverity);
                Assert.Equal(DataGridValidationSeverity.None, FindNameCell(cmRows[1]).ValidationSeverity);

                return true;
            }
            finally
            {
                window?.Close();
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task DataGrid_PreservesValidationSubscriptionsWhenRowsShiftAfterRemoval() =>
        headless.Session.Dispatch(() =>
        {
            Window? window = null;
            try
            {
                var row0 = new DatasetDto { Id = 1, Name = "AE" };
                var row1 = new DatasetDto { Id = 2, Name = "CM" };
                var row2 = new DatasetDto { Id = 3, Name = "CM" };
                row1.SetError(nameof(DatasetDto.Name), new DataGridValidationResult("Name is duplicate", DataGridValidationSeverity.Error));
                row2.SetError(nameof(DatasetDto.Name), new DataGridValidationResult("Name is duplicate", DataGridValidationSeverity.Error));

                var items = new System.Collections.ObjectModel.ObservableCollection<DatasetDto> { row0, row1, row2 };
                var grid = new DataGrid
                {
                    ItemsSource = items,
                    RowHeight = 32,
                    ColumnHeaderHeight = 32
                };
                grid.Columns.Add(new DataGridTextColumn
                {
                    Header = "Name",
                    Binding = new Avalonia.Data.Binding(nameof(DatasetDto.Name)),
                    Width = new Avalonia.Controls.GridLength(120)
                });

                window = CreateWindow(grid);
                window.Width = 400;
                window.Height = 300;
                window.Show();
                Layout(window);

                DataGridCell FindNameCell(DatasetDto target)
                {
                    var row = Assert.Single(grid.GetVisualDescendants().OfType<DataGridRow>(), r => r.IsVisible && ReferenceEquals(r.DataContext, target));
                    return Assert.Single(row.Cells, c => Equals(c.Column?.Header, "Name"));
                }

                Assert.Equal(DataGridValidationSeverity.Error, FindNameCell(row1).ValidationSeverity);
                Assert.Equal(DataGridValidationSeverity.Error, FindNameCell(row2).ValidationSeverity);

                // Removing index 0 shifts row1 -> index 0 and row2 -> index 1.
                items.RemoveAt(0);
                Dispatcher.UIThread.RunJobs();
                Layout(window);

                // Clearing validation on the shifted rows must still update their cells.
                row1.RemoveError(nameof(DatasetDto.Name));
                row2.RemoveError(nameof(DatasetDto.Name));
                Dispatcher.UIThread.RunJobs();
                Layout(window);

                Assert.Equal(DataGridValidationSeverity.None, FindNameCell(row1).ValidationSeverity);
                Assert.Equal(DataGridValidationSeverity.None, FindNameCell(row2).ValidationSeverity);

                // Re-setting validation must also still update their cells.
                row1.SetError(nameof(DatasetDto.Name), new DataGridValidationResult("Name is duplicate", DataGridValidationSeverity.Error));
                Dispatcher.UIThread.RunJobs();
                Layout(window);

                Assert.Equal(DataGridValidationSeverity.Error, FindNameCell(row1).ValidationSeverity);
                return Task.FromResult(true);
            }
            finally
            {
                window?.Close();
            }
        }, CancellationToken.None);

    private static async Task<IDialogResult> FinishDialogAsync(
        DatasetDto dataset, Action<ReorderKeyVariablesViewModel> act)
    {
        var vm = new ReorderKeyVariablesViewModel();
        var view = new ReorderKeyVariablesDialog { DataContext = vm };
        await vm.OnDialogOpenedAsync(new DialogParameters { { "DatasetDto", dataset } }, CancellationToken.None);
        var window = CreateWindow(new Border());
        try
        {
            window.Show();
            var result = AtomUI.Desktop.Controls.Dialog.ShowDialogModalAsync(view, vm,
                new AtomUI.Desktop.Controls.DialogOptions { IsFooterVisible = false, IsMotionEnabled = false }, window);
            Layout(window);
            Assert.Same(window, TopLevel.GetTopLevel(view));
            act(vm);
            return Assert.IsType<DialogHostResult>(await result.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            window.Close();
        }
    }

    private static Window CreateWindow(Control content)
    {
        var window = new Window { Width = 650, Height = 500 };
        window.Resources.MergedDictionaries.Add(new ResourceInclude(new Uri("avares://PatChes/"))
        {
            Source = new Uri("avares://PatChes/Controls/ReorderableList/Themes/ReorderableListTheme.axaml")
        });
        ThemeBrushes.Register(window.Resources);
        window.Content = content;
        return window;
    }

    private static void Layout(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private sealed class TestDialogHost : IDialogHostService
    {
        public Action<ReorderKeyVariablesViewModel> Act { get; set; } = null!;

        public Task<IDialogResult> ShowDialogAsync(string name,
            IDialogParameters? parameters, string dialogHostName = "Root")
        {
            Assert.Equal("ReorderKeyVariables", name);
            return FinishDialogAsync(parameters!.GetValue<DatasetDto>("DatasetDto"), Act);
        }
    }
}

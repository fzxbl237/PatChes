using AsyncNavigation.Core;
using AtomUI.Desktop.Controls;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using PatChes.Controls.Arc;
using PatChes.Controls.DataGrid;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.Validations;
using PatChes.Validations.Form;
using PatChes.ViewModels;
using PatChes.ViewModels.Defines;
using PatChes.ViewModels.Dialogs;
using PatChes.Views;
using PatChes.Views.Defines;
using PatChes.Views.Dialogs;
using SqlSugar;
using ComboBox = AtomUI.Desktop.Controls.ComboBox;
using DataGrid = PatChes.Controls.DataGrid.DataGrid;
using DataGridCell = PatChes.Controls.DataGrid.DataGridCell;
using DataGridEditAction = PatChes.Controls.DataGrid.DataGridEditAction;
using DataGridRow = PatChes.Controls.DataGrid.DataGridRow;
using DictionaryEntity = PatChes.Models.Dictionary;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.Xpt.Tests;

[Collection(HeadlessUiCollection.Name)]
public sealed class DefineViewsDuplicateValidationTests(TrialDesignHeadlessFixture headless)
{
    [Fact]
    public Task ValueLevelDatasetDropdownShowsNameAndLabelAndCommitsName() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-value-level-dataset-");
            Window? window = null;
            try
            {
                using var db = CreateDb(directory.FullName);
                db.CodeFirst.InitTables(typeof(Dataset), typeof(Comment));
                const string name = "SUPPSV";
                const string label = "Supplemental Qualifiers of SV";
                db.Insertable(new Dataset { ProjectId = 1, Name = name, Label = label }).ExecuteCommand();
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
                using var services = BuildServices(db, project);
                var datasets = new DatasetService(db, services.GetRequiredService<IIssueService>(), project, services.GetRequiredService<ILookupStore>());
                var view = new ValueLevelsView();
                var grid = view.FindControl<DataGrid>("ValueLevelsGrid")!;
                var column = Assert.IsType<DataGridAutoCompleteColumn>(Assert.Single(grid.Columns, col => Equals(col.Header, "Dataset")));
                column.OptionsAsyncLoader = new DatasetOptionsAsyncLoader(datasets);
                var model = new ValueLevelDto { Order = 1 };
                grid.ItemsSource = new[] { model };
                grid.CornerRadius = new CornerRadius(0);
                window = CreateWindow(view);
                window.Show();
                Layout(window);

                var colIndex = grid.Columns.IndexOf(column);
                var cellRect = grid.GetCellScreenRect(0, colIndex, window);
                var point = new Point(cellRect.X + 10, cellRect.Y + cellRect.Height / 2);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Assert.Equal(new DataGridCellPosition(0, colIndex), grid.CurrentCellPosition);
                window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.None, null);
                Layout(window);

                var editor = Assert.IsAssignableFrom<AutoComplete>(grid.ActiveEditor);
                Assert.NotNull(column.OptionTemplate);
                Assert.Same(column.OptionTemplate, editor.OptionTemplate);
                var popup = Assert.Single(editor.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>());
                for (var i = 0; i < 100 && !popup.IsOpen; i++)
                {
                    await Task.Delay(20);
                    Layout(window);
                }
                Assert.True(popup.IsOpen);
                var candidates = Assert.Single(popup.Child!.GetVisualDescendants().OfType<AtomUI.Desktop.Controls.Primitives.CandidateList>());
                var candidate = Assert.IsType<AutoCompleteOption>(Assert.Single(candidates.Items));
                var item = Assert.IsAssignableFrom<Control>(candidates.ContainerFromItem(candidate));
                var visibleTexts = item.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>()
                    .Where(block => block.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(block.Text))
                    .Select(block => block.Text);
                Assert.Equal(new[] { name, label }, visibleTexts);

                Assert.True(candidates.TrySetCandidateItemSelected(candidate));
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
                Layout(window);
                Assert.Equal(name, editor.Value);
                window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.None, null);
                Layout(window);
                Assert.False(grid.IsEditing);
                Assert.Equal(name, model.Dataset);
            }
            finally
            {
                window?.Close();
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Theory]
    [InlineData(800)]
    [InlineData(1000)]
    public Task EditMethod_LongTextKeepsFormAligned(int ownerWidth) =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-method-dialog-");
            Window? window = null;
            try
            {
                using var db = CreateDb(directory.FullName);
                db.CodeFirst.InitTables(typeof(Document));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var validator = new MethodValidator();
                var vm = new MethodViewModel(messages, null!, services.GetRequiredService<IDocumentService>(), project,
                    new FormMethodValidator(services.GetRequiredService<IMethodService>()), validator);
                var model = new MethodDto
                {
                    Id = 1,
                    UniqueId = "MT.ABLFL",
                    Name = "Derive baseline flag",
                    Type = "Computation",
                    Description = string.Concat(Enumerable.Repeat("Use the last non-missing result before treatment. ", 40)),
                    ExpressionContext = string.Join('\n', Enumerable.Repeat("SDTM baseline observation", 20)),
                    ExpressionCode = string.Concat(Enumerable.Repeat("last_non_missing_before_treatment_", 30))
                };
                await vm.OnDialogOpenedAsync(new DialogParameters { { "Model", model } }, CancellationToken.None);
                var view = new MethodDialog { DataContext = vm };
                window = CreateWindow(new Border());
                window.Width = ownerWidth;
                window.Height = 800;
                window.Show();
                var result = Dialog.ShowDialogModalAsync(view, vm,
                    new DialogOptions { IsFooterVisible = false, IsMotionEnabled = false }, window);
                Layout(window);

                var form = Assert.Single(view.GetVisualDescendants().OfType<Form>());
                var items = form.GetVisualDescendants().OfType<FormItem>().Where(item => item.FieldName is not null).ToArray();
                var id = Assert.IsType<LineEdit>(Assert.Single(items, item => item.FieldName == "UniqueId").Content);
                Assert.True(vm.IsInEditMode);
                Assert.False(id.IsEnabled);
                Assert.Equal(model.UniqueId, id.Text);
                var inputX = Assert.NotNull(id.TranslatePoint(new Point(), form)).X;
                var labelX = LabelEnd(Assert.Single(items, item => item.FieldName == "UniqueId"));

                var expectedText = new[] { model.Description, model.ExpressionContext, model.ExpressionCode };
                var areas = items.Select(item => item.Content).OfType<TextArea>().ToArray();
                Assert.Equal(expectedText, areas.Select(area => area.Text));
                foreach (var area in areas)
                {
                    var scroll = Assert.Single(area.GetVisualDescendants().OfType<AtomUI.Desktop.Controls.ScrollViewer>());
                    Assert.True(scroll.Viewport.Height > 0);
                    Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
                    Assert.True(scroll.Extent.Width <= scroll.Viewport.Width + 1);
                    Assert.Equal(areas[0].Bounds.Height, area.Bounds.Height, precision: 0);
                }

                foreach (var item in items)
                {
                    var input = Assert.IsAssignableFrom<Control>(item.Content);
                    var x = Assert.NotNull(input.TranslatePoint(new Point(), form)).X;
                    Assert.True(Math.Abs(x - inputX) <= 1, $"{item.FieldName} input starts at {x}, expected {inputX}.");
                    Assert.Equal(labelX, LabelEnd(item), precision: 0);
                    if (input is TextArea)
                        Assert.Equal(id.Bounds.Width, input.Bounds.Width, precision: 0);
                }

                var submit = Assert.Single(form.GetVisualDescendants().OfType<SubmitButton>());
                submit.RaiseEvent(new RoutedEventArgs(SubmitButton.SubmitEvent));
                var confirmed = Assert.IsType<DialogHostResult>(await result.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.Equal(DialogButtonResult.Yes, confirmed.Result);
                Assert.NotNull(confirmed.Parameters);
                var saved = confirmed.Parameters.GetValue<MethodDto>("Model");
                Assert.Equal(expectedText, new[] { saved.Description, saved.ExpressionContext, saved.ExpressionCode });
                return true;

                double LabelEnd(FormItem item)
                {
                    var label = Assert.Single(item.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>(), block => block.Name == "PART_Colon");
                    return Assert.NotNull(label.TranslatePoint(new Point(label.Bounds.Width, 0), form)).X;
                }
            }
            finally
            {
                window?.Close();
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Theory]
    [InlineData(800)]
    [InlineData(1000)]
    public Task EditCommentAndDocument_LongValuesKeepFormAligned(int ownerWidth) =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-comment-document-dialogs-");
            var window = CreateWindow(new Border());
            window.Width = ownerWidth;
            window.Height = 800;
            try
            {
                using var db = CreateDb(directory.FullName);
                db.CodeFirst.InitTables(typeof(Document));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var title = string.Concat(Enumerable.Repeat("Annotated case report form ", 30));
                var document = new Document { ProjectId = 1, UniqueId = "LF.ACRF", Title = title, Href = "acrf.pdf" };
                document.Id = db.Insertable(document).ExecuteReturnIdentity();
                var comment = new CommentDto
                {
                    Id = 1, UniqueId = "COM.ACRF", DocumentUniqueId = document.UniqueId, Pages = "73 75 77 80",
                    Description = string.Concat(Enumerable.Repeat("See the annotated case report form for this field. ", 40))
                };
                var commentValidator = new CommentValidator(project);
                var commentVm = new CommentViewModel(messages, services.GetRequiredService<IDocumentService>(),
                    new FormCommentValidator(project, services.GetRequiredService<ICommentService>(), commentValidator), project, commentValidator);
                await commentVm.OnDialogOpenedAsync(new DialogParameters { { "Model", comment } }, CancellationToken.None);
                var commentView = new CommentDialog { DataContext = commentVm };

                window.Show();
                var commentResult = Dialog.ShowDialogModalAsync(commentView, commentVm,
                    new DialogOptions { IsFooterVisible = false, IsMotionEnabled = false }, window);
                Layout(window);
                var commentForm = VisibleForm(commentView);
                AssertFormColumnsAligned(commentForm, 4);
                Assert.False(Assert.IsType<LineEdit>(FormInput(commentForm, "UniqueId")).IsEnabled);
                Assert.Equal(comment.Description, Assert.IsType<TextArea>(FormInput(commentForm, "Description")).Text);
                Assert.Equal(document.Id, commentVm.SelectedDocumentOption?.Document?.Id);
                SubmitForm(commentForm);
                Assert.Equal(DialogButtonResult.Yes, Assert.IsType<DialogHostResult>(await commentResult.WaitAsync(TimeSpan.FromSeconds(5))).Result);
                Layout(window);

                var documentVm = new DocumentViewModel(messages, null!, new FormDocumentValidator(), project, new DocumentValidator());
                var model = new DocumentDto { Id = document.Id, UniqueId = document.UniqueId, Title = title, Href = document.Href };
                await documentVm.OnDialogOpenedAsync(new DialogParameters { { "Model", model } }, CancellationToken.None);
                var documentView = new DocumentDialog { DataContext = documentVm };
                var documentResult = Dialog.ShowDialogModalAsync(documentView, documentVm,
                    new DialogOptions { IsFooterVisible = false, IsMotionEnabled = false }, window);
                Layout(window);
                var documentForm = VisibleForm(documentView);
                AssertFormColumnsAligned(documentForm, 3);
                Assert.Equal(title, Assert.IsType<LineEdit>(FormInput(documentForm, "Title")).Text);
                SubmitForm(documentForm);
                Assert.Equal(DialogButtonResult.Yes, Assert.IsType<DialogHostResult>(await documentResult.WaitAsync(TimeSpan.FromSeconds(5))).Result);
                return true;
            }
            finally
            {
                window.Close();
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Theory]
    [InlineData(800)]
    [InlineData(1000)]
    public Task ProjectDialogs_KeepFormAlignedWithLongDescriptionAndAcrossSteps(int ownerWidth) =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-project-dialogs-");
            var window = CreateWindow(new Border());
            window.Width = ownerWidth;
            window.Height = 800;
            try
            {
                using var db = CreateDb(directory.FullName);
                db.CodeFirst.InitTables(typeof(Project));
                var projects = new ProjectService(db, null!, null!, null!);
                using var messages = new MessageService();
                var validator = new ProjectValidator();
                var description = string.Join('\n', Enumerable.Repeat("Long protocol description that wraps within the form.", 30));
                var project = new ProjectDto { ProjectCode = "STUDY-01", ProtocolCode = "P-01", ProtocolDescription = description, DrugCode = "D-01" };
                var editVm = new EditProjectViewModel(validator, new FormProjectValidator(projects));
                await editVm.OnDialogOpenedAsync(new DialogParameters { { "Project", project }, { "IsNotEditMode", false } }, CancellationToken.None);
                var editView = new ProjectDialog { DataContext = editVm };

                window.Show();
                var editResult = Dialog.ShowDialogModalAsync(editView, editVm,
                    new DialogOptions { IsFooterVisible = false, IsMotionEnabled = false }, window);
                Layout(window);
                var editForm = VisibleForm(editView);
                AssertFormColumnsAligned(editForm, 4);
                Assert.False(Assert.IsType<LineEdit>(FormInput(editForm, "ProjectCode")).IsEnabled);
                Assert.Equal(description, Assert.IsType<TextArea>(FormInput(editForm, "ProtocolDescription")).Text);
                await editVm.ConfirmCommand.ExecuteAsync(null);
                Assert.Equal(DialogButtonResult.Yes, Assert.IsType<DialogHostResult>(await editResult.WaitAsync(TimeSpan.FromSeconds(5))).Result);
                Layout(window);

                var newVm = new NewProjectViewModel(validator, new FormProjectValidator(projects), projects, messages);
                await newVm.OnDialogOpenedAsync(null, CancellationToken.None);
                var newView = new NewProjectDialog { DataContext = newVm };
                var newResult = Dialog.ShowDialogModalAsync(newView, newVm,
                    new DialogOptions { IsFooterVisible = false, IsMotionEnabled = false }, window);
                Layout(window);
                await newVm.NextStepCommand.ExecuteAsync(null);
                Assert.Equal(0, newVm.CurrentStep);
                Assert.True(newVm.HasStepError);
                newVm.Project.ProjectCode = project.ProjectCode;
                newVm.Project.ProtocolCode = project.ProtocolCode;
                newVm.Project.DrugCode = project.DrugCode;
                newVm.Project.ProtocolDescription = description;
                Layout(window);
                var basicForm = VisibleForm(newView);
                var inputX = AssertFormColumnsAligned(basicForm, 4);
                Assert.Equal(description, Assert.IsType<TextArea>(FormInput(basicForm, "ProtocolDescription")).Text);

                await newVm.NextStepCommand.ExecuteAsync(null);
                Layout(window);
                Assert.Equal(1, newVm.CurrentStep);
                var configForm = VisibleForm(newView);
                Assert.NotSame(basicForm, configForm);
                Assert.Equal(inputX, AssertFormColumnsAligned(configForm, 6), precision: 0);
                newVm.PreviousStepCommand.Execute(null);
                Layout(window);
                Assert.Same(basicForm, VisibleForm(newView));
                Assert.Equal(inputX, AssertFormColumnsAligned(basicForm, 4), precision: 0);

                newVm.CancelCommand.Execute(null);
                Assert.Equal(DialogButtonResult.Cancel, Assert.IsType<DialogHostResult>(await newResult.WaitAsync(TimeSpan.FromSeconds(5))).Result);
                return true;
            }
            finally
            {
                window.Close();
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task DefineValidationDialog_LongSelectedStandardKeepsFormAligned() =>
        headless.Session.Dispatch(async () =>
        {
            var window = CreateWindow(new Border());
            try
            {
                var standard = string.Concat(Enumerable.Repeat("Legacy data standard ", 30));
                var vm = new DefineValidationConfigViewModel();
                await vm.OnDialogOpenedAsync(new DialogParameters
                {
                    { "Config", new ProjectConfigDto { DataStandardVersion = standard } }
                }, CancellationToken.None);
                var view = new DefineValidationConfigDialog { DataContext = vm };
                window.Show();
                var result = Dialog.ShowDialogModalAsync(view, vm,
                    new DialogOptions { IsFooterVisible = false, IsMotionEnabled = false }, window);
                Layout(window);

                var form = VisibleForm(view);
                AssertFormColumnsAligned(form, 3);
                Assert.Equal(standard, Assert.IsType<ComboBox>(FormInput(form, "DataStandardVersion")).SelectedItem);
                vm.ConfirmCommand.Execute(null);
                Assert.Equal(DialogButtonResult.OK, Assert.IsType<DialogHostResult>(await result.WaitAsync(TimeSpan.FromSeconds(5))).Result);
                return true;
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);

    [Fact]
    public Task AddDictionary_UsesBundledVersionsAndSubmittingRequiresValidForm() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-dictionary-dialog-");
            Window? window = null;
            try
            {
                using var db = CreateDb(directory.FullName);
                db.CodeFirst.InitTables(typeof(DictionaryEntity));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var dictionaries = services.GetRequiredService<IDictionaryService>();
                var validator = new DictionaryValidator(dictionaries);
                var vm = new DictionaryViewModel(messages, new FormDictionaryValidator(dictionaries, validator), project, dictionaries, validator);
                var model = new DictionaryDto { UniqueId = "DICT.1" };
                await vm.OnDialogOpenedAsync(new DialogParameters { { "Model", model } }, CancellationToken.None);
                var view = new DictionaryDialog { DataContext = vm };
                window = CreateWindow(new Border());
                window.Height = 650;
                window.Show();
                var result = Dialog.ShowDialogModalAsync(view, vm,
                    new DialogOptions { IsFooterVisible = false, IsMotionEnabled = false }, window);
                Layout(window);

                var form = Assert.Single(view.GetVisualDescendants().OfType<Form>());
                var versionInput = Assert.Single(form.GetVisualDescendants().OfType<FormItem>(), item => item.FieldName == "Version1");
                var versionDropdown = Assert.Single(form.GetVisualDescendants().OfType<FormItem>(), item => item.FieldName == "Version2");
                Assert.True(versionInput.IsVisible);
                Assert.False(versionDropdown.IsVisible);
                var inputX = AssertFormColumnsAligned(form, 5);

                var versionsLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                model.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(DictionaryDto.ShowComboBox) && model.ShowComboBox)
                        versionsLoaded.TrySetResult();
                };
                var dictionaryNameEditor = Assert.Single(form.GetVisualDescendants().OfType<AutoComplete>());
                dictionaryNameEditor.SetCurrentValue(AbstractAutoComplete.ValueProperty, "MedDRA");
                await versionsLoaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Layout(window);
                Assert.Equal("MedDRA", model.DictionaryName);
                Assert.False(versionInput.IsVisible);
                Assert.True(versionDropdown.IsVisible);
                Assert.Equal(inputX, AssertFormColumnsAligned(form, 5), precision: 0);
                var versionEditor = Assert.Single(versionDropdown.GetVisualDescendants().OfType<ComboBox>());
                Assert.Contains("26.1", versionEditor.ItemsSource!.Cast<string>());
                versionEditor.SetCurrentValue(ComboBox.SelectedItemProperty, "26.1");
                Assert.Equal("26.1", model.Version);

                var submit = Assert.Single(form.GetVisualDescendants().OfType<SubmitButton>());
                var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                form.SubmitFailed += (_, _) => failed.TrySetResult();

                submit.RaiseEvent(new RoutedEventArgs(SubmitButton.SubmitEvent));
                await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(result.IsCompleted);

                model.Name = "Medical Dictionary";
                Layout(window);
                submit.RaiseEvent(new RoutedEventArgs(SubmitButton.SubmitEvent));
                var confirmed = Assert.IsType<DialogHostResult>(await result.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.Equal(DialogButtonResult.Yes, confirmed.Result);
                Assert.NotNull(confirmed.Parameters);
                Assert.Same(model, confirmed.Parameters.GetValue<DictionaryDto>("Model"));
                return true;
            }
            finally
            {
                window?.Close();
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task AddCodeList_OkKeepsInvalidDialogOpenThenCreatesAndLinksVariable() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-codelist-dialog-");
            Window? window = null;
            try
            {
                using var db = CreateDb(directory.FullName);
                db.CodeFirst.InitTables(typeof(Variable), typeof(Comment), typeof(Method), typeof(CodeList), typeof(Term), typeof(DictionaryEntity));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
                db.Insertable(new Variable { ProjectId = 1, DatasetName = "DM", VariableName = "SEX", Label = "Sex", DataType = "text" }).ExecuteCommand();
                const string newId = "CL.TEST'1";
                db.Insertable(new[]
                {
                    new CodeList { ProjectId = 1, UniqueId = "SEX", Name = "Existing list", Type = "text" },
                    new CodeList { ProjectId = 2, UniqueId = newId, Name = "Other project", Type = "text" },
                    new CodeList { ProjectId = 1, CdiscDataType = CdiscDataType.Adam, UniqueId = newId, Name = "Other data type", Type = "text" }
                }).ExecuteCommand();

                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var comments = services.GetRequiredService<ICommentService>();
                var variables = services.GetRequiredService<IVariableService>();
                var codeLists = services.GetRequiredService<ICodeListService>();
                var vm = new CodeListDialogViewModel(db, project, comments, variables, codeLists);
                var view = new CodeListDialog { DataContext = vm };
                var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                view.AttachedToVisualTree += (_, _) => opened.TrySetResult();
                using var dialogs = new ServiceCollection().AddKeyedSingleton<Control>("CodeListDialog", view).BuildServiceProvider();
                window = CreateWindow(new Border());
                window.Height = 650;
                window.Show();
                var host = new DialogHostService(dialogs, () => window);
                var page = new CodeListsViewModel(codeLists, comments, null!, host, null!, messages, null!, project,
                    variables, null!, new CodeListValidator(), services.GetRequiredService<ILookupStore>());

                var result = page.AddCodeListFromVariableCommand.ExecuteAsync(null);
                await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await Task.Delay(400); // Allow the hosted dialog's opening animation to finish before hit-testing it.
                var ok = Assert.IsType<AtomUI.Desktop.Controls.Button>(view.FindControl<AtomUI.Desktop.Controls.Button>("CodeListOkButton"));
                var error = Assert.IsType<Avalonia.Controls.TextBlock>(view.FindControl<Avalonia.Controls.TextBlock>("SubmissionErrorText"));
                var idEditor = Assert.IsType<LineEdit>(view.FindControl<LineEdit>("CodeListIdInput"));

                async Task ClickOkAsync()
                {
                    Layout(window);
                    var point = Assert.NotNull(ok.TranslatePoint(new Point(ok.Bounds.Width / 2, ok.Bounds.Height / 2), window));
                    Assert.True(ok.IsEffectivelyEnabled);
                    Assert.True(ok.IsEffectivelyVisible);
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                    await Assert.IsAssignableFrom<Task>(vm.SaveCommand.ExecutionTask).WaitAsync(TimeSpan.FromSeconds(5));
                    Layout(window);
                }

                await ClickOkAsync();
                Assert.False(result.IsCompleted);
                Assert.True(error.IsVisible);
                Assert.Contains("Select the variable", error.Text);

                vm.SelectedVariable = Assert.Single(vm.Variables);
                Assert.Equal("SEX", vm.CodeListDto.UniqueId);
                await ClickOkAsync();
                Assert.False(result.IsCompleted);
                Assert.True(error.IsVisible);
                Assert.Contains("already exists", error.Text);
                Assert.Equal(0, db.Queryable<Variable>().Single().CodeListId);

                idEditor.SetCurrentValue(LineEdit.TextProperty, newId);
                Assert.False(error.IsVisible);
                var terminology = FindTerminologyEditor(view);
                var versions = await codeLists.GetSdtmCtVersionsAsync();
                Assert.Equal(new[] { string.Empty }.Concat(versions.Select(version => $"SDTM {version}")),
                    terminology.ItemsSource!.Cast<string>());
                Assert.True(string.IsNullOrEmpty(vm.CodeListDto.Terminology));
                terminology.SetCurrentValue(ComboBox.SelectedItemProperty, "SDTM 2026-09-25");
                await ClickOkAsync();
                await result.WaitAsync(TimeSpan.FromSeconds(5));
                var saved = db.Queryable<CodeList>().Single(x => x.ProjectId == 1 && x.CdiscDataType == CdiscDataType.Sdtm && x.UniqueId == newId);
                Assert.Equal("Sex", saved.Name);
                Assert.Equal("SDTM 2026-09-25", saved.Terminology);
                var linked = db.Queryable<Variable>().Single();
                Assert.Equal(saved.Id, linked.CodeListId);
                Assert.Equal(saved.UniqueId, linked.CodeListUniqueId);
                return true;
            }
            finally
            {
                window?.Close();
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task EditCodeList_PreservesLegacyTerminologyAndUsesConfiguredCatalog(bool hasCatalog) =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-codelist-ct-");
            Window? window = null;
            try
            {
                var settingPath = Path.Combine(directory.FullName, "cdisc_setting.db");
                using (var connection = new SqliteConnection($"Data Source={settingPath};Pooling=False"))
                {
                    connection.Open();
                    if (hasCatalog)
                    {
                        using var command = connection.CreateCommand();
                        command.CommandText = """
                            CREATE TABLE sdtm_ct_version (bit_index INTEGER PRIMARY KEY, version_date TEXT UNIQUE NOT NULL);
                            INSERT INTO sdtm_ct_version VALUES (0, '2026-01-01'), (1, '2026-02-01');
                            """;
                        command.ExecuteNonQuery();
                    }
                }

                using var db = CreateDb(directory.FullName, settingPath);
                db.CodeFirst.InitTables(typeof(CodeList), typeof(Comment), typeof(Term));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
                const string legacyTerminology = "SDTM 2008-12-31";
                var id = db.Insertable(new CodeList
                {
                    ProjectId = 1, UniqueId = "CL.LEGACY", Name = "Legacy list", Type = "text", Terminology = legacyTerminology
                }).ExecuteReturnIdentity();
                var model = new CodeListDto
                {
                    Id = id, ProjectId = 1, UniqueId = "CL.LEGACY", Name = "Legacy list", Type = "text", Terminology = legacyTerminology
                };

                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var comments = services.GetRequiredService<ICommentService>();
                var variables = services.GetRequiredService<IVariableService>();
                var codeLists = services.GetRequiredService<ICodeListService>();
                var vm = new CodeListDialogViewModel(db, project, comments, variables, codeLists);
                var view = new CodeListDialog { DataContext = vm };
                var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                view.AttachedToVisualTree += (_, _) => opened.TrySetResult();
                using var dialogs = new ServiceCollection().AddKeyedSingleton<Control>("CodeListDialog", view).BuildServiceProvider();
                window = CreateWindow(new Border());
                window.Height = 650;
                window.Show();
                var host = new DialogHostService(dialogs, () => window);
                var page = new CodeListsViewModel(codeLists, comments, null!, host, null!, messages, null!, project,
                    variables, null!, new CodeListValidator(), services.GetRequiredService<ILookupStore>());

                var result = page.EditCodeListCommand.ExecuteAsync(model);
                await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await Task.Delay(400); // Wait for the opening animation before submitting.
                Layout(window);
                var terminology = FindTerminologyEditor(view);
                string[] expected = hasCatalog
                    ? [string.Empty, "SDTM 2026-02-01", "SDTM 2026-01-01", legacyTerminology]
                    : [string.Empty, legacyTerminology];
                Assert.Equal(expected, terminology.ItemsSource!.Cast<string>());
                Assert.Equal(legacyTerminology, terminology.SelectedItem);
                Assert.Equal(legacyTerminology, vm.CodeListDto.Terminology);

                if (hasCatalog)
                    terminology.SetCurrentValue(ComboBox.SelectedItemProperty, string.Empty);
                await vm.SaveCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Null(vm.SubmissionError);
                await result.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(hasCatalog ? string.Empty : legacyTerminology, db.Queryable<CodeList>().Single().Terminology);
                return true;
            }
            finally
            {
                window?.Close();
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task CodeListsGrid_TerminologyUsesCatalogAndCommitsThroughComboBox() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-codelist-ct-grid-");
            Window? window = null;
            try
            {
                using var db = CreateDb(directory.FullName);
                db.CodeFirst.InitTables(typeof(CodeList), typeof(Term), typeof(Comment), typeof(Variable), typeof(ValueLevel), typeof(Issue));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
                const string legacy = "SDTM 2008-12-31";
                db.Insertable(new CodeList { ProjectId = 1, UniqueId = "CL.LEGACY", Name = "Legacy list", Type = "text", Terminology = legacy })
                    .ExecuteCommand();

                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var codeLists = services.GetRequiredService<ICodeListService>();
                var vm = new CodeListsViewModel(codeLists, services.GetRequiredService<ICommentService>(), null!, null!, null!, messages,
                    null!, project, null!, null!, new CodeListValidator(), services.GetRequiredService<ILookupStore>());
                var view = new CodeListsView { DataContext = vm };
                window = CreateWindow(view);
                window.Width = 1350;
                window.Show();
                await vm.LoadCodeListsAsync();
                await Task.Delay(320); // The grid's search filter is throttled.
                vm.IsLoading = false;
                Layout(window);

                var model = Assert.Single(vm.CodeLists);
                var grid = view.FindControl<DataGrid>("CodeListsGrid")!;
                grid.CornerRadius = new CornerRadius(0);
                Layout(window);
                var column = Assert.IsType<DataGridComboBoxColumn>(Assert.Single(grid.Columns, column => Equals(column.Header, "Terminology")));
                var colIndex = grid.Columns.IndexOf(column);

                ComboBox OpenEditor(bool byMouse = false)
                {
                    if (byMouse)
                    {
                        var rect = grid.GetCellScreenRect(0, colIndex, window);
                        var point = new Point(rect.Right - 14, rect.Y + rect.Height / 2);
                        window.MouseMove(point);
                        window.MouseDown(point, MouseButton.Left);
                        window.MouseUp(point, MouseButton.Left);
                    }
                    else
                    {
                        Assert.True(grid.BeginEdit(0, colIndex));
                    }
                    Layout(window);
                    var editor = Assert.IsAssignableFrom<ComboBox>(grid.ActiveEditor);
                    Assert.True(editor.IsDropDownOpen);
                    return editor;
                }

                void ClickOption(ComboBox editor, string value)
                {
                    var index = Array.IndexOf(editor.ItemsSource!.Cast<string>().ToArray(), value);
                    Assert.InRange(index, 0, editor.ItemCount - 1);
                    editor.ScrollIntoView(index);
                    Layout(window);
                    var option = Assert.IsAssignableFrom<AtomUI.Desktop.Controls.ComboBoxItem>(editor.ContainerFromIndex(index));
                    var root = TopLevel.GetTopLevel(option);
                    Assert.NotNull(root);
                    var point = Assert.NotNull(option.TranslatePoint(new Point(option.Bounds.Width / 2, option.Bounds.Height / 2), root));
                    root.MouseMove(point);
                    root.MouseDown(point, MouseButton.Left);
                    root.MouseUp(point, MouseButton.Left);
                    Layout(window);
                    Assert.False(editor.IsDropDownOpen);
                }

                var combo = OpenEditor(byMouse: true);
                var versions = await codeLists.GetSdtmCtVersionsAsync();
                var expected = new[] { string.Empty }.Concat(versions.Select(version => $"SDTM {version}")).Append(legacy);
                Assert.Equal(expected, combo.ItemsSource!.Cast<string>());
                Assert.Equal(legacy, combo.SelectedItem);
                var editActions = new List<DataGridEditAction>();
                grid.CellEditEnding += (_, args) => editActions.Add(args.EditAction);
                const string updated = "SDTM 2025-09-26";
                ClickOption(combo, updated);
                Assert.False(grid.IsEditing);
                Assert.Equal(updated, model.Terminology);
                Assert.Equal(updated, grid.GetCellDisplayText(column, model));
                Assert.True(vm.HasChanges);

                // Escape after moving the popup's keyboard candidate must not change the cell or discard the page.
                combo = OpenEditor();
                Assert.True(combo.Focus());
                window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Layout(window);
                Assert.False(combo.IsDropDownOpen);
                Assert.False(grid.IsEditing);
                Assert.Same(model, Assert.Single(vm.CodeLists));
                Assert.Equal(updated, model.Terminology);
                Assert.True(vm.HasChanges);

                combo = OpenEditor();
                combo.IsDropDownOpen = false; // Dismiss without selecting an option.
                Layout(window);
                Assert.False(grid.IsEditing);
                Assert.Equal(updated, model.Terminology);

                Assert.Equal([DataGridEditAction.Commit, DataGridEditAction.Cancel, DataGridEditAction.Cancel], editActions);
                Assert.Equal(legacy, db.Queryable<CodeList>().Single().Terminology);
                await vm.SaveCommand.ExecuteAsync(null);
                Assert.Equal(updated, db.Queryable<CodeList>().Single().Terminology);

                Layout(window);
                combo = OpenEditor();
                Assert.Equal(updated, combo.SelectedItem);
                ClickOption(combo, string.Empty);
                Assert.False(grid.IsEditing);
                Assert.Equal(string.Empty, Assert.Single(vm.CodeLists).Terminology);
                await vm.SaveCommand.ExecuteAsync(null);
                Assert.Equal(string.Empty, db.Queryable<CodeList>().Single().Terminology);
                return true;
            }
            finally
            {
                window?.Close();
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task TermsGrid_DisplaysAndEditsParentCodeListVersionFromRowMenu() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-terms-codelist-menu-");
            Window? window = null;
            try
            {
                using var db = CreateDb(directory.FullName);
                db.CodeFirst.InitTables(typeof(CodeList), typeof(Term), typeof(Comment), typeof(Variable), typeof(ValueLevel), typeof(Issue));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
                const string original = "SDTM 2025-09-26";
                const string updated = "SDTM 2026-09-25";
                var listId = db.Insertable(new CodeList
                {
                    ProjectId = 1, UniqueId = "MBTESTCD", Name = "Microbiology Test Code", Type = "text",
                    Terminology = original, CodeListRef = "CL.MBTESTCD", Code = "C120527"
                }).ExecuteReturnIdentity();
                var unversionedId = db.Insertable(new CodeList
                {
                    ProjectId = 1, UniqueId = "CUSTOM", Name = "Custom list", Type = "text"
                }).ExecuteReturnIdentity();
                var firstId = db.Insertable(new Term
                {
                    ProjectId = 1, CodeListId = listId, CodeListUniqueId = "MBTESTCD", Order = 1, Name = "HBEAG",
                    Code = "C96663", DecodedValue = "Custom decode"
                }).ExecuteReturnIdentity();
                var secondId = db.Insertable(new Term
                {
                    ProjectId = 1, CodeListId = listId, CodeListUniqueId = "MBTESTCD", Order = 2, Name = "HBSAB"
                }).ExecuteReturnIdentity();
                var unversionedTermId = db.Insertable(new Term
                {
                    ProjectId = 1, CodeListId = unversionedId, CodeListUniqueId = "CUSTOM", Order = 1, Name = "Custom"
                }).ExecuteReturnIdentity();
                db.Insertable(new Variable { ProjectId = 1, CodeListId = listId, CodeListUniqueId = "MBTESTCD" }).ExecuteCommand();
                db.Insertable(new ValueLevel { ProjectId = 1, CodeListId = listId, CodeListUniqueId = "MBTESTCD" }).ExecuteCommand();

                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var codeLists = services.GetRequiredService<ICodeListService>();
                var comments = services.GetRequiredService<ICommentService>();
                var dialogVm = new CodeListDialogViewModel(db, project, comments, services.GetRequiredService<IVariableService>(), codeLists);
                var dialog = new CodeListDialog { DataContext = dialogVm };
                using var dialogs = new ServiceCollection().AddKeyedSingleton<Control>("CodeListDialog", dialog).BuildServiceProvider();
                var host = new DialogHostService(dialogs, () => window);
                var vm = new TermsViewModel(services.GetRequiredService<ITermService>(), db, codeLists, comments,
                    services.GetRequiredService<IIssueService>(), host, messages, null!, project, new TermValidator(),
                    services.GetRequiredService<ILookupStore>());
                var view = new TermsView { DataContext = vm };
                window = CreateWindow(view);
                window.Width = 1350;
                window.Height = 650;
                window.Show();
                await vm.LoadTermsAsync();
                await Task.Delay(320);
                vm.IsLoading = false;
                Layout(window);

                var grid = view.FindControl<DataGrid>("TermsGrid")!;
                grid.CornerRadius = new CornerRadius(0);
                var column = Assert.IsType<DataGridAutoCompleteColumn>(Assert.Single(grid.Columns, column => column.Header == "CodeList"));
                var colIndex = grid.Columns.IndexOf(column);
                Assert.Equal(nameof(TermDto.CodeListUniqueId), column.BindingPath);
                int FindRowIndex(int id)
                {
                    var match = Assert.Single(vm.Terms, term => term.Id == id);
                    return grid.FindItemRowIndex(match);
                }
                Tag FindTag(int id)
                {
                    Assert.True(grid.TryGetHostedDisplayControl(FindRowIndex(id), colIndex, out var hosted));
                    return Assert.Single(hosted!.GetVisualDescendants().OfType<Tag>());
                }
                Assert.Equal(original, FindTag(firstId).Text);
                Assert.True(FindTag(firstId).IsEffectivelyVisible);
                Assert.Equal(original, FindTag(secondId).Text);
                Assert.False(FindTag(unversionedTermId).IsVisible);

                // Leave a term edit unsaved while editing its parent list.
                var first = Assert.Single(vm.Terms, term => term.Id == firstId);
                first.DecodedValue = "Unsaved decode";
                var cellRect = grid.GetCellScreenRect(FindRowIndex(firstId), colIndex, window);
                var point = new Point(cellRect.X + 10, cellRect.Y + cellRect.Height / 2);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                Layout(window);
                var menu = Assert.IsType<AtomUI.Desktop.Controls.ContextMenu>(grid.RowContextMenu);
                Assert.True(menu.IsOpen);
                var editItem = Assert.Single(menu.Items.OfType<AtomUI.Desktop.Controls.MenuItem>(), item => Equals(item.Header, "Edit CodeList"));
                Assert.Same(first, editItem.CommandParameter);
                Assert.True(editItem.IsEffectivelyEnabled);
                var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                dialog.AttachedToVisualTree += (_, _) => opened.TrySetResult();
                var popupRoot = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(editItem));
                var menuPoint = Assert.NotNull(editItem.TranslatePoint(new Point(editItem.Bounds.Width / 2, editItem.Bounds.Height / 2), popupRoot));
                popupRoot.MouseMove(menuPoint);
                popupRoot.MouseDown(menuPoint, MouseButton.Left);
                popupRoot.MouseUp(menuPoint, MouseButton.Left);
                await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await Task.Delay(400); // Wait for the hosted dialog's opening animation before clicking OK.
                Layout(window);
                var terminology = FindTerminologyEditor(dialog);
                Assert.Equal(original, terminology.SelectedItem);
                Assert.Equal(listId, dialogVm.CodeListDto.Id);
                terminology.SetCurrentValue(ComboBox.SelectedItemProperty, updated);
                async Task ClickOkAsync()
                {
                    Layout(window);
                    var ok = Assert.IsType<AtomUI.Desktop.Controls.Button>(dialog.FindControl<AtomUI.Desktop.Controls.Button>("CodeListOkButton"));
                    var okPoint = Assert.NotNull(ok.TranslatePoint(new Point(ok.Bounds.Width / 2, ok.Bounds.Height / 2), window));
                    window.MouseMove(okPoint);
                    window.MouseDown(okPoint, MouseButton.Left);
                    window.MouseUp(okPoint, MouseButton.Left);
                    await Assert.IsAssignableFrom<Task>(dialogVm.SaveCommand.ExecutionTask).WaitAsync(TimeSpan.FromSeconds(5));
                }

                dialogVm.CodeListDto.UniqueId = " custom ";
                await ClickOkAsync();
                Assert.Contains("already exists", dialogVm.SubmissionError);
                Assert.True(vm.EditCodeListCommand.IsRunning);
                Assert.Equal(original, db.Queryable<CodeList>().InSingle(listId).Terminology);
                Assert.Equal(original, FindTag(firstId).Text);

                dialogVm.CodeListDto.UniqueId = "MBTESTCD2";
                await ClickOkAsync();
                Assert.Null(dialogVm.SubmissionError);
                await Assert.IsAssignableFrom<Task>(vm.EditCodeListCommand.ExecutionTask).WaitAsync(TimeSpan.FromSeconds(5));
                Layout(window);

                Assert.Equal(updated, db.Queryable<CodeList>().InSingle(listId).Terminology);
                Assert.Equal(updated, FindTag(firstId).Text);
                Assert.Equal(updated, FindTag(secondId).Text);
                Assert.False(FindTag(unversionedTermId).IsVisible);
                Assert.Equal("MBTESTCD2", first.CodeListUniqueId);
                Assert.Equal("Unsaved decode", first.DecodedValue);
                Assert.True(vm.HasChanges);
                var savedTerm = db.Queryable<Term>().InSingle(firstId);
                Assert.Equal(("MBTESTCD2", "HBEAG", "C96663", "Custom decode"),
                    (savedTerm.CodeListUniqueId, savedTerm.Name, savedTerm.Code, savedTerm.DecodedValue));
                Assert.Equal("MBTESTCD2", db.Queryable<Term>().InSingle(secondId).CodeListUniqueId);
                Assert.Equal("MBTESTCD2", db.Queryable<Variable>().Single().CodeListUniqueId);
                Assert.Equal("MBTESTCD2", db.Queryable<ValueLevel>().Single().CodeListUniqueId);
                return true;
            }
            finally
            {
                window?.Close();
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task TermsGrid_UsesParentCtVersionAndOpensWithoutNciCode(bool hasVersionCatalog) =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-terms-ct-grid-");
            Window? window = null;
            try
            {
                var settingPath = Path.Combine(directory.FullName, "cdisc_setting.db");
                using (var connection = new SqliteConnection($"Data Source={settingPath};Pooling=False"))
                {
                    connection.Open();
                    using var command = connection.CreateCommand();
                    command.CommandText = """
                        CREATE TABLE code_list_reference (code_list_ref TEXT PRIMARY KEY, code_list_code TEXT, code_list_name TEXT, extensible TEXT);
                        INSERT INTO code_list_reference VALUES ('CL.CT', 'C100', 'Reference list', 'Yes');
                        CREATE TABLE code_list_term (id INTEGER PRIMARY KEY, code_list_ref TEXT, code_value TEXT, code TEXT, decoded_value TEXT);
                        INSERT INTO code_list_term VALUES (1, 'CL.CT', 'SHARED', 'C102', 'Latest decode'),
                            (2, 'CL.CT', 'LATEST', 'C104', 'Latest only');
                        """;
                    if (hasVersionCatalog)
                        command.CommandText += """
                            CREATE TABLE sdtm_ct_version (bit_index INTEGER PRIMARY KEY, version_date TEXT UNIQUE NOT NULL);
                            INSERT INTO sdtm_ct_version VALUES (0, '2025-09-26'), (1, '2026-09-25');
                            CREATE TABLE sdtm_ct_code_list (code_list_ref TEXT, code_list_code TEXT, version_mask_lo INTEGER, version_mask_hi INTEGER);
                            INSERT INTO sdtm_ct_code_list VALUES ('CL.CT', 'C100', 3, 0), ('CL.OTHER', 'C200', 3, 0);
                            CREATE TABLE sdtm_ct_term (id INTEGER PRIMARY KEY, code_list_ref TEXT, code_value TEXT, code TEXT,
                                decoded_value TEXT, version_mask_lo INTEGER, version_mask_hi INTEGER);
                            INSERT INTO sdtm_ct_term VALUES (1, 'CL.CT', 'SHARED', 'C101', 'Historical decode', 1, 0),
                                (2, 'CL.CT', 'SHARED', 'C102', 'Latest decode', 2, 0),
                                (3, 'CL.CT', 'HISTORICAL', 'C103', 'Historical only', 1, 0),
                                (4, 'CL.CT', 'LATEST', 'C104', 'Latest only', 2, 0),
                                (5, 'CL.OTHER', 'OTHER', 'C201', 'Other list', 1, 0);
                            """;
                    command.ExecuteNonQuery();
                }

                using var db = CreateDb(directory.FullName, settingPath);
                db.CodeFirst.InitTables(typeof(CodeList), typeof(Term), typeof(Issue));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
                const string historical = "SDTM 2025-09-26";
                void AddTerm(string listId, string? version, string? code, string? reference = null)
                {
                    var id = db.Insertable(new CodeList
                    {
                        ProjectId = 1, UniqueId = listId, Name = listId, Type = "text", Terminology = version,
                        Code = code, CodeListRef = reference
                    }).ExecuteReturnIdentity();
                    db.Insertable(new Term { ProjectId = 1, CodeListId = id, CodeListUniqueId = listId, Order = 1 }).ExecuteCommand();
                }

                AddTerm("HIST", historical, "C100");
                AddTerm("NEW", "2026-09-25", "C100");
                AddTerm("REF", historical, null, "CL.OTHER");
                AddTerm("CUSTOM", historical, null);
                AddTerm("UNKNOWN", "SDTM 2008-12-31", "C100");
                AddTerm("UNVERSIONED", null, "C100");

                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var vm = new TermsViewModel(services.GetRequiredService<ITermService>(), db,
                    services.GetRequiredService<ICodeListService>(), services.GetRequiredService<ICommentService>(),
                    services.GetRequiredService<IIssueService>(), null!, messages, null!, project, new TermValidator(),
                    services.GetRequiredService<ILookupStore>());
                var view = new TermsView { DataContext = vm };
                window = CreateWindow(view);
                window.Width = 1350;
                window.Show();
                await vm.LoadTermsAsync();
                await Task.Delay(320); // The initial search filter is throttled.
                vm.IsLoading = false;
                Layout(window);

                var grid = view.FindControl<DataGrid>("TermsGrid")!;
                grid.CornerRadius = new CornerRadius(0); // Headless hit testing doesn't descend through the rounded table clip.
                var column = Assert.Single(grid.Columns, column => Equals(column.Header, "Term"));
                var colIndex = grid.Columns.IndexOf(column);
                async Task<(AutoComplete Editor, AtomUI.Desktop.Controls.Primitives.CandidateList List)> OpenEditorAsync(string listId, string? typedText = null)
                {
                    Layout(window);
                    var model = Assert.Single(vm.Terms, item => item.CodeListUniqueId == listId);
                    var rowIndex = grid.FindItemRowIndex(model);
                    if (typedText == null)
                    {
                        Assert.True(grid.BeginEdit(rowIndex, colIndex));
                    }
                    else
                    {
                        var rect = grid.GetCellScreenRect(rowIndex, colIndex, window);
                        var point = new Point(rect.X + 10, rect.Y + rect.Height / 2);
                        window.MouseMove(point);
                        window.MouseDown(point, MouseButton.Left);
                        window.MouseUp(point, MouseButton.Left);
                        Assert.Equal(new DataGridCellPosition(rowIndex, colIndex), grid.CurrentCellPosition);
                        window.KeyTextInput(typedText);
                    }
                    Layout(window);
                    var editor = Assert.IsAssignableFrom<AutoComplete>(grid.ActiveEditor);
                    if (typedText != null)
                        Assert.Equal(typedText, editor.Value);
                    var popup = Assert.Single(editor.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>());
                    for (var i = 0; i < 100 && !popup.IsOpen; i++)
                    {
                        await Task.Delay(20);
                        Layout(window);
                    }
                    Assert.True(popup.IsOpen, $"Expected visible Term popup for {listId}");
                    var list = Assert.Single(popup.Child!.GetVisualDescendants().OfType<AtomUI.Desktop.Controls.Primitives.CandidateList>());
                    return (editor, list);
                }

                async Task CheckOptionsAsync(string listId, params string[] expected)
                {
                    var (_, list) = await OpenEditorAsync(listId);
                    var actual = list.Items.Select(item => Assert.IsType<PatChes.Models.AutoCompleteOption.TermCompleteOption>(item)).ToArray();
                    Assert.Equal(expected.Order(), actual.Where(option => option.IsEnabled).Select(option => option.Content?.ToString()).Order());
                    if (expected.Length == 0)
                    {
                        var empty = Assert.Single(actual);
                        Assert.False(empty.IsEnabled);
                        Assert.Null(empty.CodeListTerm);
                        Assert.False(list.TrySetCandidateItemSelected(0));
                    }
                    grid.CancelEdit();
                }

                await CheckOptionsAsync("NEW", hasVersionCatalog ? ["SHARED", "LATEST"] : []);
                await CheckOptionsAsync("REF", hasVersionCatalog ? ["OTHER"] : []);
                await CheckOptionsAsync("UNKNOWN");
                await CheckOptionsAsync("UNVERSIONED", "SHARED", "LATEST");
                var (customEditor, _) = await OpenEditorAsync("CUSTOM");
                window.KeyTextInput("Custom value");
                Layout(window);
                Assert.Equal("Custom value", customEditor.Value);
                grid.CommitEdit();
                Assert.Equal("Custom value", Assert.Single(vm.Terms, term => term.CodeListUniqueId == "CUSTOM").Name);

                if (hasVersionCatalog)
                {
                    await CheckOptionsAsync("HIST", "HISTORICAL", "SHARED");
                    var (_, list) = await OpenEditorAsync("HIST", "SH");
                    var target = Assert.Single(list.Items.OfType<IAutoCompleteOption>());
                    Assert.Equal("SHARED", target.Content);
                    Assert.True(list.TrySetCandidateItemSelected(target));
                    list.HandleKeyDown(new KeyEventArgs { Key = Key.Enter, RoutedEvent = InputElement.KeyDownEvent });
                    var model = Assert.Single(vm.Terms, term => term.CodeListUniqueId == "HIST");
                    grid.CommitEdit();
                    Assert.Equal("SHARED", model.Name);
                    for (var i = 0; i < 100 && model.Code != "C101"; i++)
                        await Task.Delay(20);
                    Assert.Equal("C101", model.Code);
                    Assert.Equal("Historical decode", model.DecodedValue);
                }
                else
                {
                    await CheckOptionsAsync("HIST");
                }

                await vm.SaveCommand.ExecuteAsync(null);
                var saved = db.Queryable<Term>().ToList();
                Assert.Equal("Custom value", Assert.Single(saved, term => term.CodeListUniqueId == "CUSTOM").Name);
                if (hasVersionCatalog)
                {
                    var historicalTerm = Assert.Single(saved, term => term.CodeListUniqueId == "HIST");
                    Assert.Equal("C101", historicalTerm.Code);
                    Assert.Equal("Historical decode", historicalTerm.DecodedValue);

                    var (editor, _) = await OpenEditorAsync("HIST");
                    Assert.Equal("SHARED", editor.Value);
                    var input = Assert.Single(editor.GetVisualDescendants().OfType<LineEdit>());
                    input.SelectAll();
                    window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.None, null);
                    Layout(window);
                    Assert.True(string.IsNullOrEmpty(editor.Value));
                    grid.CommitEdit();
                    await vm.SaveCommand.ExecuteAsync(null);
                    var cleared = db.Queryable<Term>().InSingle(historicalTerm.Id);
                    Assert.True(string.IsNullOrEmpty(cleared.Name));
                    Assert.True(string.IsNullOrEmpty(cleared.Code));
                    Assert.True(string.IsNullOrEmpty(cleared.DecodedValue));
                }
                return true;
            }
            finally
            {
                window?.Close();
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Theory]
    [InlineData(false, "2024-09-27", "CL.MUSCTSCD", "C127269", "BODYFATP", "C139218", "Body Fat Percentage")]
    [InlineData(false, "2026-03-27", "CL.MUSCTSCD", "C127269", "BODYFATP", "C139218", "Total Body Fat/Total Body Mass")]
    [InlineData(false, "2026-09-25", "CL.DOMAIN", "C66734", "LC", "C228235", "Lab Test Results in Conventional Units")]
    [InlineData(false, "2026-09-25", "CL.MBTESTCD", "C120527", "HBEAG", "C96663", "Hepatitis B Virus e Antigen")]
    [InlineData(false, "2026-09-25", "CL.MBTEST", "C120528", "Hepatitis B Virus e Antigen", "C96663", "")]
    [InlineData(true, "2025-09-26", "CL.MBTESTCD", null, "HBEAG", "C96663", "Hepatitis B Virus e Antigen")]
    [InlineData(true, "2025-09-26", "CL.MBTESTCD", "C66734", "HBEAG", "C96663", "Hepatitis B Virus e Antigen")]
    [InlineData(true, "2025-09-26", "CL.MBTEST", "C120528", "Hepatitis B Virus e Antigen", "C96663", "")]
    [InlineData(true, "2024-09-27", "CL.MUSCTSCD", "C127269", "BODYFATP", "C139218", "Body Fat Percentage")]
    [InlineData(true, "2026-03-27", "CL.MUSCTSCD", "C127269", "BODYFATP", "C139218", "Total Body Fat/Total Body Mass")]
    [InlineData(true, "2015-09-25", "CL.DIPARMCD", null, "BATCH", "C104504", "Batch Number")]
    [InlineData(true, "2008-12-31", "CL.MUSCTSCD", "C127269", "BODYFATP", "", "")]
    public Task EditingTerm_DisplaysAndSavesTheDecodeFromItsBundledCtVersion(
        bool useDialog, string version, string reference, string? listCode, string value, string code, string decode) =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-terms-bundled-ct-");
            Window? window = null;
            try
            {
                using var db = CreateDb(directory.FullName);
                db.CodeFirst.InitTables(typeof(CodeList), typeof(Term), typeof(Issue), typeof(Variable),
                    typeof(Comment), typeof(Method), typeof(DictionaryEntity));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                using var files = new LiteDB.LiteDatabase(new MemoryStream());
                var listService = services.GetRequiredService<ICodeListService>();
                var termService = services.GetRequiredService<ITermService>();
                var model = new CodeListDto
                {
                    UniqueId = "TEST", Name = "Test", Type = "text", ProjectId = 1,
                    Code = listCode, CodeListRef = reference, Terminology = $"SDTM {version}"
                };
                model.Id = db.Insertable(model.ToEntity()).ExecuteReturnIdentity();
                db.Insertable(new Term { ProjectId = 1, CodeListId = model.Id, CodeListUniqueId = model.UniqueId, Order = 1 })
                    .ExecuteCommand();
                const string customDecode = "Project-specific antigen label";
                var hasSavedOverride = reference == "CL.MBTESTCD";
                if (hasSavedOverride)
                {
                    db.Insertable(new Term
                    {
                        ProjectId = 1, CodeListId = model.Id, CodeListUniqueId = model.UniqueId, Order = 2,
                        Name = "HBSAG", Code = "C100456", DecodedValue = customDecode
                    }).ExecuteCommand();
                }

                window = CreateWindow(new Border());
                window.Width = 1350;
                window.Height = 780;
                var dialogVm = new EditTermsViewModel(listService, termService, services.GetRequiredService<IVariableService>(),
                    project, messages, null!, new TermValidator(), db, files, null!);
                var dialog = new EditTermsDialog { DataContext = dialogVm };
                var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                dialog.AttachedToVisualTree += (_, _) => opened.TrySetResult();
                using var dialogs = new ServiceCollection().AddKeyedSingleton<Control>("EditTermsDialog", dialog).BuildServiceProvider();
                var host = new DialogHostService(dialogs, () => window);
                var gridVm = new TermsViewModel(termService, db, listService, services.GetRequiredService<ICommentService>(),
                    services.GetRequiredService<IIssueService>(), host, messages, null!, project, new TermValidator(),
                    services.GetRequiredService<ILookupStore>());
                var view = new TermsView { DataContext = gridVm };
                window.Content = view;
                window.Show();
                await gridVm.LoadTermsAsync();
                await Task.Delay(320); // The initial search filter is throttled.
                gridVm.IsLoading = false;
                var grid = view.FindControl<DataGrid>("TermsGrid")!;
                var term = Assert.Single(gridVm.Terms, item => item.Order == 1);
                Task? editTerms = null;
                if (useDialog)
                {
                    editTerms = gridVm.EditTermsCommand.ExecuteAsync(term);
                    await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    await Task.Delay(400); // Let the hosted dialog finish opening before hit-testing.
                    grid = dialog.FindControl<DataGrid>("DataGrid")!;
                    term = Assert.Single(dialogVm.Terms, item => item.Order == 1);
                }

                grid.CornerRadius = new CornerRadius(0); // Headless hit testing through the table clip.
                Layout(window);
                var termCol = Assert.Single(grid.Columns, c => Equals(c.Header, "Term"));
                var termColIndex = grid.Columns.IndexOf(termCol);
                var termRowIndex = grid.FindItemRowIndex(term);
                var cellRect = grid.GetCellScreenRect(termRowIndex, termColIndex, window);
                var point = new Point(cellRect.X + 10, cellRect.Y + cellRect.Height / 2);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Assert.Equal(new DataGridCellPosition(termRowIndex, termColIndex), grid.CurrentCellPosition);
                var hasCandidate = code.Length != 0;
                window.KeyTextInput(hasCandidate && value == "BODYFATP" ? "BODYFATP"[..^1] : value);
                Layout(window);
                var editor = Assert.IsAssignableFrom<AutoComplete>(grid.ActiveEditor);
                var popup = Assert.Single(editor.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>());
                for (var i = 0; i < 100 && !popup.IsOpen; i++)
                {
                    await Task.Delay(20);
                    Layout(window);
                }
                Assert.True(popup.IsOpen);
                var candidates = Assert.Single(popup.Child!.GetVisualDescendants().OfType<AtomUI.Desktop.Controls.Primitives.CandidateList>());
                if (hasCandidate)
                {
                    var candidate = Assert.Single(candidates.Items.OfType<PatChes.Models.AutoCompleteOption.TermCompleteOption>(),
                        option => Equals(option.Content, value));
                    Assert.Equal(decode, candidate.Synonyms);
                    Assert.Equal(decode.Length == 0, candidate.SynonymsIsEmpty);
                    var item = Assert.IsAssignableFrom<Control>(candidates.ContainerFromItem(candidate));
                    var visibleTexts = item.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>()
                        .Where(block => block.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(block.Text))
                        .Select(block => block.Text);
                    Assert.Contains(value, visibleTexts);
                    if (decode.Length != 0)
                        Assert.Contains(decode, visibleTexts);
                    else
                        Assert.DoesNotContain(visibleTexts, text => text != value);
                    Assert.True(candidates.TrySetCandidateItemSelected(candidate));
                    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
                    Layout(window);
                    Assert.Equal(value, editor.Value);
                    Assert.False(popup.IsOpen);
                }
                else
                {
                    var placeholder = Assert.IsAssignableFrom<IAutoCompleteOption>(Assert.Single(candidates.Items));
                    Assert.False(placeholder.IsEnabled);
                    Assert.False(candidates.TrySetCandidateItemSelected(0));
                }
                if (editTerms != null)
                {
                    var ok = Assert.Single(dialog.GetVisualDescendants().OfType<AtomUI.Desktop.Controls.Button>(),
                        button => Equals(button.Content, "OK"));
                    point = Assert.NotNull(ok.TranslatePoint(new Point(ok.Bounds.Width / 2, ok.Bounds.Height / 2), window));
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                    await editTerms.WaitAsync(TimeSpan.FromSeconds(5));
                }
                else
                {
                    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.None, null);
                    Layout(window);
                    Assert.False(grid.IsEditing);
                    Assert.Equal(value, term.Name);
                    await gridVm.SaveCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(5));
                }
                var updatedList = db.Queryable<CodeList>().InSingle(model.Id);
                Assert.Equal((model.CodeListRef, model.Code, model.Terminology),
                    (updatedList.CodeListRef, updatedList.Code, updatedList.Terminology));
                var savedTerms = db.Queryable<Term>().ToList();
                Assert.Equal(hasSavedOverride ? 2 : 1, savedTerms.Count);
                var saved = Assert.Single(savedTerms, item => item.Order == 1);
                Assert.Equal(model.Id, saved.CodeListId);
                Assert.Equal((value, code, decode), (saved.Name, saved.Code, saved.DecodedValue));
                if (hasSavedOverride)
                {
                    var existing = Assert.Single(savedTerms, item => item.Order == 2);
                    Assert.Equal((model.Id, "HBSAG", "C100456", customDecode),
                        (existing.CodeListId, existing.Name, existing.Code, existing.DecodedValue));
                }
                return true;
            }
            finally
            {
                window?.Close();
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task VariablesView_ValidatesInitialDuplicateVariablesAndRevalidatesSiblingCellsOnRename() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-dup-vars-");
            Window? window = null;
            try
            {
                using var db = CreateDb(directory.FullName);
                db.CodeFirst.InitTables(typeof(Dataset), typeof(Variable), typeof(Comment), typeof(Method), typeof(CodeList), typeof(DictionaryEntity), typeof(ValueLevel), typeof(ProjectConfig));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
                db.Insertable(new[]
                {
                    new Variable { Order = 1, DatasetName = "AE", VariableName = "STUDYID", Label = "Study Identifier", DataType = "text", Length = 12, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Variable { Order = 1, DatasetName = "AE", VariableName = "STUDYID", Label = "Study Identifier", DataType = "text", Length = 12, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Variable { Order = 2, DatasetName = "AE", VariableName = "DOMAIN", Label = "Domain Abbreviation", DataType = "text", Length = 2, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Variable { Order = 1, DatasetName = "DM", VariableName = "STUDYID", Label = "Study Identifier", DataType = "text", Length = 12, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }
                }).ExecuteCommand();

                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var vm = new VariablesViewModel(
                    services.GetRequiredService<IVariableService>(), null!, null!, null!, null!,
                    services.GetRequiredService<ICodeListService>(), services.GetRequiredService<IDictionaryService>(),
                    messages, null!, null!, null!, project, new VariableValidator(),
                    services.GetRequiredService<ILookupStore>(), null!, null!, new ProjectConfigService(db));

                await vm.LoadVariablesAsync();
                Dispatcher.UIThread.RunJobs();

                var view = new VariablesView { DataContext = vm };
                vm.ShowLoading = false;
                window = CreateWindow(view);
                window.Show();
                Layout(window);

                var grid = view.FindControl<DataGrid>("VariablesGrid")!;
                var varColumn = Assert.Single(grid.Columns, c => Equals(c.Header, "Variable"));
                DataGridValidationSeverity GetVarSeverity(VariableDto target) =>
                    grid.GetCellValidationSeverity(target, varColumn);

                // 1. Initial load: AE.STUDYID (2 rows) are duplicate; AE.DOMAIN and DM.STUDYID are NOT duplicate.
                var aeStudyIds = vm.Variables.Where(v => v.DatasetName == "AE" && v.VariableName == "STUDYID").ToList();
                Assert.Equal(2, aeStudyIds.Count);
                Assert.All(aeStudyIds, v =>
                {
                    Assert.True(v.IsDuplicate);
                    Assert.Contains(v.GetErrors(nameof(VariableDto.VariableName)).Cast<DataGridValidationResult>(),
                        r => r.Message == "Variable name is duplicate" && r.Severity == DataGridValidationSeverity.Error);
                    Assert.Equal(DataGridValidationSeverity.Error, GetVarSeverity(v));
                });

                var aeDomain = Assert.Single(vm.Variables, v => v.DatasetName == "AE" && v.VariableName == "DOMAIN");
                var dmStudyId = Assert.Single(vm.Variables, v => v.DatasetName == "DM" && v.VariableName == "STUDYID");
                Assert.False(aeDomain.IsDuplicate);
                Assert.False(dmStudyId.IsDuplicate);
                Assert.Equal(DataGridValidationSeverity.None, GetVarSeverity(aeDomain));
                Assert.Equal(DataGridValidationSeverity.None, GetVarSeverity(dmStudyId));

                // 2. Rename one AE.STUDYID -> DOMAIN: clears remaining AE.STUDYID and flags sibling AE.DOMAIN!
                aeStudyIds[0].VariableName = "DOMAIN";
                await Task.Delay(120);
                Layout(window);

                Assert.False(aeStudyIds[1].IsDuplicate);
                Assert.True(aeStudyIds[0].IsDuplicate);
                Assert.True(aeDomain.IsDuplicate);
                Assert.Equal(DataGridValidationSeverity.None, GetVarSeverity(aeStudyIds[1]));
                Assert.Equal(DataGridValidationSeverity.Error, GetVarSeverity(aeStudyIds[0]));
                Assert.Equal(DataGridValidationSeverity.Error, GetVarSeverity(aeDomain));

                return true;
            }
            finally
            {
                window?.Close();
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task CodeListsCommentsDictionariesDocumentsMethodsTerms_ValidateInitialAndSiblingDuplicates() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-dup-all-");
            try
            {
                using var db = CreateDb(directory.FullName);
                db.CodeFirst.InitTables(typeof(Dataset), typeof(Variable), typeof(ValueLevel), typeof(CodeList), typeof(Term), typeof(Comment), typeof(Method), typeof(DictionaryEntity), typeof(Document), typeof(Issue));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };

                // Seed duplicate CodeLists (also unreferenced -> tests Error not overwritten by Warning!)
                db.Insertable(new[]
                {
                    new CodeList { UniqueId = "CL.NY", Name = "No Yes", Type = "text", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new CodeList { UniqueId = "CL.NY", Name = "No Yes", Type = "text", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new CodeList { UniqueId = "CL.SEX", Name = "Sex", Type = "text", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }
                }).ExecuteCommand();

                // Seed duplicate Comments
                db.Insertable(new[]
                {
                    new Comment { UniqueId = "COM.1", Description = "Same desc", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Comment { UniqueId = "COM.1", Description = "Same desc", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Comment { UniqueId = "COM.2", Description = "Unique desc", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }
                }).ExecuteCommand();

                // Seed duplicate Dictionaries
                db.Insertable(new[]
                {
                    new DictionaryEntity { UniqueId = "DICT.1", Name = "MedDRA", DictionaryName = "MedDRA", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new DictionaryEntity { UniqueId = "DICT.1", Name = "MedDRA", DictionaryName = "MedDRA", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new DictionaryEntity { UniqueId = "DICT.2", Name = "WHODrug", DictionaryName = "WHODrug", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }
                }).ExecuteCommand();

                // Seed duplicate Documents
                db.Insertable(new[]
                {
                    new Document { UniqueId = "DOC.1", Title = "CRF", Href = "acrf.pdf", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Document { UniqueId = "DOC.1", Title = "CRF", Href = "acrf.pdf", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Document { UniqueId = "DOC.2", Title = "CSDRG", Href = "csdrg.pdf", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }
                }).ExecuteCommand();

                // Seed duplicate Methods
                db.Insertable(new[]
                {
                    new Method { UniqueId = "MT.1", Name = "Calc", Type = "Computation", Description = "Desc", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Method { UniqueId = "MT.1", Name = "Calc", Type = "Computation", Description = "Desc", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Method { UniqueId = "MT.2", Name = "Other", Type = "Computation", Description = "Desc", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }
                }).ExecuteCommand();

                // Seed duplicate Terms (within same CodeListUniqueId)
                var clId = db.Queryable<CodeList>().First(c => c.UniqueId == "CL.SEX").Id;
                db.Insertable(new[]
                {
                    new Term { Order = 1, CodeListId = clId, CodeListUniqueId = "CL.SEX", Name = "M", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Term { Order = 2, CodeListId = clId, CodeListUniqueId = "CL.SEX", Name = "M", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new Term { Order = 3, CodeListId = clId, CodeListUniqueId = "CL.SEX", Name = "F", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }
                }).ExecuteCommand();

                using var services = BuildServices(db, project);
                using var messages = new MessageService();

                // --- CodeLists ---
                var clVm = new CodeListsViewModel(
                    services.GetRequiredService<ICodeListService>(), null!, null!, null!, null!, messages, null!,
                    project, null!, null!, new CodeListValidator(), services.GetRequiredService<ILookupStore>());
                await clVm.LoadCodeListsAsync();
                await Task.Delay(320);
                Dispatcher.UIThread.RunJobs();
                var dupCls = clVm.CodeLists.Where(c => c.UniqueId == "CL.NY").ToList();
                var sexCl = Assert.Single(clVm.CodeLists, c => c.UniqueId == "CL.SEX");
                Assert.All(dupCls, cl =>
                {
                    Assert.True(cl.IsUniqueIdDuplicate);
                    Assert.Contains(cl.GetErrors(nameof(CodeListDto.UniqueId)).Cast<DataGridValidationResult>(),
                        r => r.Message == "CodeList Id is duplicate" && r.Severity == DataGridValidationSeverity.Error);
                });
                dupCls[0].UniqueId = "CL.SEX";
                await Task.Delay(120);
                Dispatcher.UIThread.RunJobs();
                Assert.False(dupCls[1].IsUniqueIdDuplicate);
                Assert.DoesNotContain(dupCls[1].GetErrors(nameof(CodeListDto.UniqueId)).Cast<DataGridValidationResult>(),
                    r => r.Message == "CodeList Id is duplicate");
                Assert.True(sexCl.IsUniqueIdDuplicate);
                Assert.Contains(sexCl.GetErrors(nameof(CodeListDto.UniqueId)).Cast<DataGridValidationResult>(),
                    r => r.Message == "CodeList Id is duplicate" && r.Severity == DataGridValidationSeverity.Error);

                // --- Comments ---
                var comVm = new CommentsViewModel(
                    messages, null!, services.GetRequiredService<ICommentService>(), null!, null!, null!, null!, null!, null!,
                    project, new CommentValidator(project), null!, services.GetRequiredService<ILookupStore>());
                await comVm.LoadCommentsAsync();
                await Task.Delay(320);
                Dispatcher.UIThread.RunJobs();
                var dupComs = comVm.Comments.Where(c => c.UniqueId == "COM.1").ToList();
                var com2 = Assert.Single(comVm.Comments, c => c.UniqueId == "COM.2");
                Assert.All(dupComs, c => Assert.Contains(c.GetErrors(nameof(CommentDto.UniqueId)).Cast<DataGridValidationResult>(),
                    r => r.Message == "Duplicate Id" && r.Severity == DataGridValidationSeverity.Error));
                dupComs[0].UniqueId = "COM.2";
                await Task.Delay(120);
                Dispatcher.UIThread.RunJobs();
                Assert.DoesNotContain(dupComs[1].GetErrors(nameof(CommentDto.UniqueId)).Cast<DataGridValidationResult>(),
                    r => r.Message == "Duplicate Id");
                Assert.Contains(com2.GetErrors(nameof(CommentDto.UniqueId)).Cast<DataGridValidationResult>(),
                    r => r.Message == "Duplicate Id" && r.Severity == DataGridValidationSeverity.Error);

                // --- Dictionaries ---
                var dictVm = new DictionariesViewModel(
                    services.GetRequiredService<IDictionaryService>(), messages, null!, null!, null!,
                    project, new DictionaryValidator(services.GetRequiredService<IDictionaryService>()), null!);
                await dictVm.LoadDictionariesAsync();
                Dispatcher.UIThread.RunJobs();
                var dupDicts = dictVm.Dictionaries.Where(d => d.UniqueId == "DICT.1").ToList();
                var dict2 = Assert.Single(dictVm.Dictionaries, d => d.UniqueId == "DICT.2");
                Assert.All(dupDicts, d => Assert.Contains(d.GetErrors(nameof(DictionaryDto.UniqueId)).Cast<DataGridValidationResult>(),
                    r => r.Message == "Dictionary unique id is duplicate" && r.Severity == DataGridValidationSeverity.Error));
                dupDicts[0].UniqueId = "DICT.2";
                await Task.Delay(120);
                Dispatcher.UIThread.RunJobs();
                Assert.DoesNotContain(dupDicts[1].GetErrors(nameof(DictionaryDto.UniqueId)).Cast<DataGridValidationResult>(),
                    r => r.Message == "Dictionary unique id is duplicate");
                Assert.Contains(dict2.GetErrors(nameof(DictionaryDto.UniqueId)).Cast<DataGridValidationResult>(),
                    r => r.Message == "Dictionary unique id is duplicate" && r.Severity == DataGridValidationSeverity.Error);

                // --- Documents ---
                var docVm = new DocumentsViewModel(
                    messages, null!, services.GetRequiredService<IDocumentService>(), null!, null!, null!,
                    project, new DocumentValidator(), null!);
                await docVm.LoadDocumentsAsync();
                Dispatcher.UIThread.RunJobs();
                var dupDocs = docVm.Documents.Where(d => d.UniqueId == "DOC.1").ToList();
                var doc2 = Assert.Single(docVm.Documents, d => d.UniqueId == "DOC.2");
                Assert.All(dupDocs, d => Assert.Contains(d.GetErrors(nameof(DocumentDto.UniqueId)).Cast<DataGridValidationResult>(),
                    r => r.Message == "Duplicate Id" && r.Severity == DataGridValidationSeverity.Error));
                dupDocs[0].UniqueId = "DOC.2";
                await Task.Delay(120);
                Dispatcher.UIThread.RunJobs();
                Assert.DoesNotContain(dupDocs[1].GetErrors(nameof(DocumentDto.UniqueId)).Cast<DataGridValidationResult>(),
                    r => r.Message == "Duplicate Id");
                Assert.Contains(doc2.GetErrors(nameof(DocumentDto.UniqueId)).Cast<DataGridValidationResult>(),
                    r => r.Message == "Duplicate Id" && r.Severity == DataGridValidationSeverity.Error);

                // --- Methods ---
                var mtVm = new MethodsViewModel(
                    messages, null!, services.GetRequiredService<IMethodService>(), null!, null!, null!,
                    project, null!, null!, new MethodValidator(), null!, services.GetRequiredService<ILookupStore>());
                await mtVm.LoadMethodsAsync();
                await Task.Delay(320);
                Dispatcher.UIThread.RunJobs();
                Assert.False(mtVm.HasChanges);
                var dupMts = mtVm.Methods.Where(m => m.UniqueId == "MT.1").ToList();
                var mt2 = Assert.Single(mtVm.Methods, m => m.UniqueId == "MT.2");
                Assert.All(dupMts, m => Assert.Contains(m.GetErrors(nameof(MethodDto.UniqueId)).Cast<DataGridValidationResult>(),
                    r => r.Message == "Method id is duplicate" && r.Severity == DataGridValidationSeverity.Error));
                dupMts[0].UniqueId = "MT.2";
                await Task.Delay(120);
                Dispatcher.UIThread.RunJobs();
                Assert.DoesNotContain(dupMts[1].GetErrors(nameof(MethodDto.UniqueId)).Cast<DataGridValidationResult>(),
                    r => r.Message == "Method id is duplicate");
                Assert.Contains(mt2.GetErrors(nameof(MethodDto.UniqueId)).Cast<DataGridValidationResult>(),
                    r => r.Message == "Method id is duplicate" && r.Severity == DataGridValidationSeverity.Error);
                Assert.False(mt2.HasChanged);

                // --- Terms ---
                var termVm = new TermsViewModel(
                    services.GetRequiredService<ITermService>(), db, services.GetRequiredService<ICodeListService>(),
                    null!, null!, null!, messages, null!, project, new TermValidator(), services.GetRequiredService<ILookupStore>());
                await termVm.LoadTermsAsync();
                await Task.Delay(320);
                Dispatcher.UIThread.RunJobs();
                var dupTerms = termVm.Terms.Where(t => t.Name == "M").ToList();
                var fTerm = Assert.Single(termVm.Terms, t => t.Name == "F");
                Assert.All(dupTerms, t => Assert.Contains(t.GetErrors(nameof(TermDto.Name)).Cast<DataGridValidationResult>(),
                    r => r.Message == "Term is duplicate" && r.Severity == DataGridValidationSeverity.Error));
                dupTerms[0].Name = "F";
                await Task.Delay(120);
                Dispatcher.UIThread.RunJobs();
                Assert.DoesNotContain(dupTerms[1].GetErrors(nameof(TermDto.Name)).Cast<DataGridValidationResult>(),
                    r => r.Message == "Term is duplicate");
                Assert.Contains(fTerm.GetErrors(nameof(TermDto.Name)).Cast<DataGridValidationResult>(),
                    r => r.Message == "Term is duplicate" && r.Severity == DataGridValidationSeverity.Error);

                return true;
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task StandardLabelValidation_ProjectSwitchControlsDatasetAndVariableLoadAndEdits() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-standard-labels-");
            Window? window = null;
            try
            {
                using var db = CreateDb(directory.FullName);
                App.EnsureProjectSchema(db.GetConnection("project"));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
                foreach (var projectId in new[] { 1, 2 })
                {
                    db.Insertable(new Dataset
                    {
                        Name = "DM", Label = "Local dataset label", Class = "LOCAL CLASS", Structure = "One record",
                        KeyVariables = "STUDYID", Repeating = "No", ProjectId = projectId, CdiscDataType = CdiscDataType.Sdtm
                    }).ExecuteCommand();
                    db.Insertable(new Variable
                    {
                        DatasetName = "DM", VariableName = "STUDYID", Label = "Local variable label", DataType = "text",
                        Length = 12, Origin = "Protocol", ProjectId = projectId, CdiscDataType = CdiscDataType.Sdtm
                    }).ExecuteCommand();
                }

                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var lookup = services.GetRequiredService<ILookupStore>();
                var configs = new ProjectConfigService(db);
                var datasets = new DatasetsViewModel(messages, null!, new DatasetService(db, null!, project, lookup),
                    null!, null!, null!, null!, project, null!, null!, new DatasetValidator(db), lookup, null!, null!, null!, configs);
                var variables = new VariablesViewModel(services.GetRequiredService<IVariableService>(), null!, null!, null!, null!,
                    services.GetRequiredService<ICodeListService>(), services.GetRequiredService<IDictionaryService>(), messages,
                    null!, null!, null!, project, new VariableValidator(), lookup, null!, null!, configs);

                var (dataset, variable) = await LoadRowsAsync();
                Assert.Contains(Messages(dataset, nameof(DatasetDto.Label)), message => message.Contains("Label is not standard"));
                Assert.Contains(Messages(variable, nameof(VariableDto.Label)), message => message.Contains("does not match standard variable label"));

                var configVm = new ProjectConfigViewModel(project, configs, messages);
                await configVm.OnNavigatedToAsync(null!);
                var view = new ProjectConfigView { DataContext = configVm };
                configVm.SelectedSection = configVm.SectionItems[1];
                window = CreateWindow(view);
                window.Show();
                Layout(window);
                var toggle = view.FindControl<AtomUI.Desktop.Controls.ToggleSwitch>("StandardLabelValidationSwitch");
                Assert.NotNull(toggle);
                Assert.True(toggle.IsVisible);
                Assert.True(toggle.IsChecked);
                toggle.SetCurrentValue(AtomUI.Desktop.Controls.ToggleSwitch.IsCheckedProperty, false);
                Assert.True(configVm.IsDirty);
                configVm.ResetCommand.Execute(null);
                Assert.True(toggle.IsChecked);
                toggle.SetCurrentValue(AtomUI.Desktop.Controls.ToggleSwitch.IsCheckedProperty, false);
                await configVm.SaveCommand.ExecuteAsync(null);
                Assert.False(configVm.IsDirty);
                Assert.False((await configs.GetDtoByProjectIdAsync(1)).ValidateStandardLabels);
                await configVm.OnNavigatedFromAsync(null!);

                (dataset, variable) = await LoadRowsAsync();
                Assert.Empty(Messages(dataset, nameof(DatasetDto.Label)));
                Assert.Empty(Messages(variable, nameof(VariableDto.Label)));
                Assert.Contains(Messages(dataset, nameof(DatasetDto.Class)), message => message.Contains("Class is not standard"));

                dataset.Label = new string('x', 41);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Length of label cannot exceed 40", Assert.Single(Messages(dataset, nameof(DatasetDto.Label))));
                dataset.Label = "";
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Label is required", Assert.Single(Messages(dataset, nameof(DatasetDto.Label))));
                await EditAndWaitForValidationAsync(variable, nameof(VariableDto.Label), () => variable.Label = "");
                Assert.Equal("Variable label cannot be empty", Assert.Single(Messages(variable, nameof(VariableDto.Label))));
                await EditAndWaitForValidationAsync(variable, nameof(VariableDto.Label), () => variable.Label = "Another local label");
                Assert.Empty(Messages(variable, nameof(VariableDto.Label)));
                await EditAndWaitForValidationAsync(variable, nameof(VariableDto.VariableName), () => variable.VariableName = "UNKNOWNVAR");
                Assert.Contains(Messages(variable, nameof(VariableDto.VariableName)), message => message.Contains("is not defined in standard variables"));

                project.CurrentProject = new Project { Id = 2 };
                (dataset, variable) = await LoadRowsAsync();
                Assert.Contains(Messages(dataset, nameof(DatasetDto.Label)), message => message.Contains("Label is not standard"));
                Assert.Contains(Messages(variable, nameof(VariableDto.Label)), message => message.Contains("does not match standard variable label"));
                return true;

                async Task<(DatasetDto Dataset, VariableDto Variable)> LoadRowsAsync()
                {
                    await datasets.LoadDatasetsAsync();
                    await variables.LoadVariablesAsync();
                    Dispatcher.UIThread.RunJobs();
                    return (Assert.Single(datasets.Datasets), Assert.Single(variables.Variables));
                }
            }
            finally
            {
                window?.Close();
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public async Task DatasetBatchDelete_ChunksIdsAndPreservesOtherScopes()
    {
        var directory = Directory.CreateTempSubdirectory("patches-dataset-batch-delete-");
        try
        {
            var sqlLog = new List<string>();
            using var db = CreateDeletionDb($"Data Source={Path.Combine(directory.FullName, "project.db")};Pooling=False",
                (sql, _) => sqlLog.Add(sql));
            db.CodeFirst.InitTables(typeof(Dataset), typeof(Variable), typeof(ValueLevel), typeof(WhereClause), typeof(Issue));
            var currentDatasets = Enumerable.Range(1, 205)
                .Select(index => new Dataset { ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, Name = $"DS{index}" })
                .ToArray();
            db.Insertable(currentDatasets.Concat(new[]
            {
                new Dataset { ProjectId = 2, CdiscDataType = CdiscDataType.Sdtm, Name = "OTHER_PROJECT" },
                new Dataset { ProjectId = 1, CdiscDataType = CdiscDataType.Adam, Name = "OTHER_TYPE" }
            }).ToArray()).ExecuteCommand();
            var projectDatasets = db.Queryable<Dataset>().Where(dataset => dataset.ProjectId == 1 && dataset.CdiscDataType == CdiscDataType.Sdtm)
                .OrderBy(dataset => dataset.Id).ToList();
            var currentParent = projectDatasets[0];
            var otherProjectParent = db.Queryable<Dataset>().Single(dataset => dataset.ProjectId == 2);
            var variableId = db.Insertable(new Variable
            {
                ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, DatasetId = currentParent.Id, DatasetName = currentParent.Name
            }).ExecuteReturnIdentity();
            var valueLevelId = db.Insertable(new ValueLevel
            {
                ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, DatasetId = currentParent.Id, Dataset = currentParent.Name
            }).ExecuteReturnIdentity();
            var otherVariableId = db.Insertable(new Variable
            {
                ProjectId = 2, CdiscDataType = CdiscDataType.Sdtm, DatasetId = otherProjectParent.Id
            }).ExecuteReturnIdentity();
            var otherValueLevelId = db.Insertable(new ValueLevel
            {
                ProjectId = 2, CdiscDataType = CdiscDataType.Sdtm, DatasetId = otherProjectParent.Id
            }).ExecuteReturnIdentity();
            db.Insertable(new[]
            {
                new WhereClause { ValueLevelId = valueLevelId, VariableId = variableId, Comparator = "EQ", Values = "A" },
                new WhereClause { ValueLevelId = otherValueLevelId, VariableId = otherVariableId, Comparator = "EQ", Values = "B" }
            }).ExecuteCommand();
            db.Insertable(new[]
            {
                CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(DatasetDto), currentParent.Id),
                CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(VariableDto), variableId),
                CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(Variable), variableId),
                CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(ValueLevelDto), valueLevelId),
                CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(ValueLevel), valueLevelId),
                CreateDeletionIssue(2, CdiscDataType.Sdtm, nameof(DatasetDto), otherProjectParent.Id),
                CreateDeletionIssue(2, CdiscDataType.Sdtm, nameof(VariableDto), otherVariableId),
                CreateDeletionIssue(2, CdiscDataType.Sdtm, nameof(ValueLevelDto), otherValueLevelId),
                CreateDeletionIssue(1, CdiscDataType.Adam, nameof(DatasetDto), db.Queryable<Dataset>().Single(dataset => dataset.CdiscDataType == CdiscDataType.Adam).Id)
            }).ExecuteCommand();

            var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
            var lookup = new NoOpLookupStore();
            var service = new DatasetService(db, new IssueService(db), project, lookup);
            var request = projectDatasets.Select(dataset => new DatasetDto
            {
                Id = dataset.Id, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
            }).ToList();
            request.AddRange(new[]
            {
                new DatasetDto { Id = projectDatasets[0].Id, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                new DatasetDto { Id = -1, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                new DatasetDto { Id = int.MaxValue, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                new DatasetDto { Id = otherProjectParent.Id, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                new DatasetDto { Id = otherProjectParent.Id, ProjectId = 2, CdiscDataType = CdiscDataType.Sdtm },
                new DatasetDto { Id = db.Queryable<Dataset>().Single(dataset => dataset.CdiscDataType == CdiscDataType.Adam).Id,
                    ProjectId = 1, CdiscDataType = CdiscDataType.Adam }
            });

            sqlLog.Clear();
            Assert.Equal(205, await service.DeleteDatasetsAsync(request));
            // Capture the operation only, excluding setup and verification queries. SQLite accepts
            // several forms of identifier quoting, and DatasetId also occurs on child tables.
            var statements = sqlLog.SelectMany(sql => sql.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                .Select(sql => sql.Replace("[", "").Replace("]", "").Replace("`", "").Replace("\"", ""))
                .ToList();
            Assert.InRange(statements.Count, 8, 20);
            Assert.Equal(2, statements.Count(sql => System.Text.RegularExpressions.Regex.IsMatch(sql, @"(?is)^SELECT\b.*\bFROM\s+Dataset\b")));
            Assert.Equal(2, statements.Count(sql => System.Text.RegularExpressions.Regex.IsMatch(sql, @"(?i)^DELETE\s+FROM\s+Dataset\b")));
            Assert.Single(lookup.RefreshedKinds, kind => kind == LookupKind.Dataset);
            Assert.Equal(2, db.Queryable<Dataset>().Count());
            Assert.Equal(1, db.Queryable<Dataset>().Count(dataset => dataset.ProjectId == 2 && dataset.CdiscDataType == CdiscDataType.Sdtm));
            Assert.Equal(1, db.Queryable<Dataset>().Count(dataset => dataset.ProjectId == 1 && dataset.CdiscDataType == CdiscDataType.Adam));
            Assert.Empty(db.Queryable<Variable>().Where(variable => variable.ProjectId == 1).ToList());
            Assert.Empty(db.Queryable<ValueLevel>().Where(valueLevel => valueLevel.ProjectId == 1).ToList());
            Assert.Empty(db.Queryable<WhereClause>().Where(whereClause => whereClause.ValueLevelId == valueLevelId).ToList());
            Assert.Single(db.Queryable<WhereClause>().Where(whereClause => whereClause.ValueLevelId == otherValueLevelId).ToList());
            Assert.Equal(4, db.Queryable<Issue>().Count());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task MethodAndCodeListBatchDelete_ValidateParentsAndHonorReferenceChoices()
    {
        var directory = Directory.CreateTempSubdirectory("patches-reference-batch-delete-");
        try
        {
            using var db = CreateDb(directory.FullName);
            db.CodeFirst.InitTables(typeof(Method), typeof(CodeList), typeof(Term), typeof(Variable), typeof(ValueLevel), typeof(Issue));
            db.Insertable(new[]
            {
                new Method { ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, UniqueId = "M1" },
                new Method { ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, UniqueId = "M2" },
                new Method { ProjectId = 2, CdiscDataType = CdiscDataType.Sdtm, UniqueId = "M_OTHER_PROJECT" },
                new Method { ProjectId = 1, CdiscDataType = CdiscDataType.Adam, UniqueId = "M_OTHER_TYPE" }
            }).ExecuteCommand();
            var methods = db.Queryable<Method>().Where(method => method.ProjectId == 1 && method.CdiscDataType == CdiscDataType.Sdtm)
                .OrderBy(method => method.Id).ToList();
            var otherMethod = db.Queryable<Method>().Single(method => method.ProjectId == 2);
            var firstVariableId = db.Insertable(new Variable
            {
                ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, MethodId = methods[0].Id, MethodUniqueId = methods[0].UniqueId
            }).ExecuteReturnIdentity();
            var secondVariableId = db.Insertable(new Variable
            {
                ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, MethodId = methods[1].Id, MethodUniqueId = methods[1].UniqueId
            }).ExecuteReturnIdentity();
            var foreignVariableId = db.Insertable(new Variable
            {
                ProjectId = 2, CdiscDataType = CdiscDataType.Sdtm, MethodId = methods[1].Id, MethodUniqueId = methods[1].UniqueId
            }).ExecuteReturnIdentity();
            var secondValueLevelId = db.Insertable(new ValueLevel
            {
                ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, MethodId = methods[1].Id, MethodUniqueId = methods[1].UniqueId
            }).ExecuteReturnIdentity();
            db.Insertable(new[]
            {
                CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(MethodDto), methods[0].Id),
                CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(MethodDto), methods[1].Id),
                CreateDeletionIssue(2, CdiscDataType.Sdtm, nameof(MethodDto), methods[1].Id)
            }).ExecuteCommand();

            db.Insertable(new[]
            {
                new CodeList { ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, UniqueId = "CL1" },
                new CodeList { ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, UniqueId = "CL2" },
                new CodeList { ProjectId = 2, CdiscDataType = CdiscDataType.Sdtm, UniqueId = "CL_OTHER_PROJECT" },
                new CodeList { ProjectId = 1, CdiscDataType = CdiscDataType.Adam, UniqueId = "CL_OTHER_TYPE" }
            }).ExecuteCommand();
            var codeLists = db.Queryable<CodeList>().Where(codeList => codeList.ProjectId == 1 && codeList.CdiscDataType == CdiscDataType.Sdtm)
                .OrderBy(codeList => codeList.Id).ToList();
            var otherCodeList = db.Queryable<CodeList>().Single(codeList => codeList.ProjectId == 2);
            var firstCodeListVariableId = db.Insertable(new Variable
            {
                ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, CodeListId = codeLists[0].Id, CodeListUniqueId = codeLists[0].UniqueId
            }).ExecuteReturnIdentity();
            var secondCodeListVariableId = db.Insertable(new Variable
            {
                ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, CodeListId = codeLists[1].Id, CodeListUniqueId = codeLists[1].UniqueId
            }).ExecuteReturnIdentity();
            var foreignCodeListVariableId = db.Insertable(new Variable
            {
                ProjectId = 2, CdiscDataType = CdiscDataType.Sdtm, CodeListId = codeLists[1].Id, CodeListUniqueId = codeLists[1].UniqueId
            }).ExecuteReturnIdentity();
            var firstCodeListValueLevelId = db.Insertable(new ValueLevel
            {
                ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, CodeListId = codeLists[0].Id, CodeListUniqueId = codeLists[0].UniqueId
            }).ExecuteReturnIdentity();
            var secondCodeListValueLevelId = db.Insertable(new ValueLevel
            {
                ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, CodeListId = codeLists[1].Id, CodeListUniqueId = codeLists[1].UniqueId
            }).ExecuteReturnIdentity();
            var dictionaryLevelId = db.Insertable(new ValueLevel
            {
                ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, DictionaryId = 3, DictionaryUniqueId = "DICT", CodeListUniqueId = "DICT"
            }).ExecuteReturnIdentity();
            var firstTermId = db.Insertable(new Term
            {
                ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, CodeListId = codeLists[0].Id, Name = "T1"
            }).ExecuteReturnIdentity();
            var secondTermId = db.Insertable(new Term
            {
                ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, CodeListId = codeLists[1].Id, Name = "T2"
            }).ExecuteReturnIdentity();
            var foreignTermId = db.Insertable(new Term
            {
                ProjectId = 2, CdiscDataType = CdiscDataType.Sdtm, CodeListId = otherCodeList.Id, Name = "T_OTHER"
            }).ExecuteReturnIdentity();
            db.Insertable(new[]
            {
                CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(CodeListDto), codeLists[0].Id),
                CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(CodeListDto), codeLists[1].Id),
                CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(TermDto), firstTermId),
                CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(TermDto), secondTermId),
                CreateDeletionIssue(2, CdiscDataType.Sdtm, nameof(CodeListDto), otherCodeList.Id),
                CreateDeletionIssue(2, CdiscDataType.Sdtm, nameof(TermDto), foreignTermId)
            }).ExecuteCommand();

            var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
            var lookup = new NoOpLookupStore();
            var issueService = new IssueService(db);
            var methodService = new MethodService(db, issueService, project, lookup, new VariableService(db, project));
            var methodRequest = methods.Select(method => new MethodDto
            {
                Id = method.Id, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
            }).ToList();
            methodRequest.Add(new MethodDto { Id = otherMethod.Id, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm });
            methodRequest.Add(new MethodDto { Id = otherMethod.Id, ProjectId = 2, CdiscDataType = CdiscDataType.Sdtm });
            Assert.Equal(2, await methodService.DeleteMethodsAsync(methodRequest,
                new Dictionary<int, bool> { [methods[0].Id] = false, [methods[1].Id] = true }));
            Assert.Equal(methods[0].Id, db.Queryable<Variable>().Single(variable => variable.Id == firstVariableId).MethodId);
            Assert.Equal(0, db.Queryable<Variable>().Single(variable => variable.Id == secondVariableId).MethodId);
            Assert.Equal(methods[1].Id, db.Queryable<Variable>().Single(variable => variable.Id == foreignVariableId).MethodId);
            Assert.Equal(0, db.Queryable<ValueLevel>().Single(valueLevel => valueLevel.Id == secondValueLevelId).MethodId);
            Assert.Equal(2, db.Queryable<Method>().Count());
            Assert.Equal(1, db.Queryable<Issue>().Count(issue => issue.EntityType == nameof(MethodDto) && issue.ProjectId == 2));
            Assert.Single(lookup.RefreshedKinds, kind => kind == LookupKind.Method);

            var codeListService = new CodeListService(db, issueService, project, lookup);
            var codeListRequest = codeLists.Select(codeList => new CodeListDto
            {
                Id = codeList.Id, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
            }).ToList();
            codeListRequest.Add(new CodeListDto { Id = otherCodeList.Id, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm });
            codeListRequest.Add(new CodeListDto { Id = otherCodeList.Id, ProjectId = 2, CdiscDataType = CdiscDataType.Sdtm });
            Assert.Equal(2, await codeListService.DeleteCodeListsAsync(codeListRequest,
                new Dictionary<int, bool> { [codeLists[0].Id] = false, [codeLists[1].Id] = true }));
            Assert.Equal(codeLists[0].Id, db.Queryable<Variable>().Single(variable => variable.Id == firstCodeListVariableId).CodeListId);
            Assert.Equal(0, db.Queryable<Variable>().Single(variable => variable.Id == secondCodeListVariableId).CodeListId);
            Assert.Equal(codeLists[1].Id, db.Queryable<Variable>().Single(variable => variable.Id == foreignCodeListVariableId).CodeListId);
            var kept = db.Queryable<ValueLevel>().Single(valueLevel => valueLevel.Id == firstCodeListValueLevelId);
            var cleared = db.Queryable<ValueLevel>().Single(valueLevel => valueLevel.Id == secondCodeListValueLevelId);
            Assert.Equal((codeLists[0].Id, codeLists[0].UniqueId), (kept.CodeListId, kept.CodeListUniqueId));
            Assert.Equal((0, string.Empty), (cleared.CodeListId, cleared.CodeListUniqueId));
            var dictionary = db.Queryable<ValueLevel>().Single(valueLevel => valueLevel.Id == dictionaryLevelId);
            Assert.Equal((0, "DICT", 3, "DICT"), (dictionary.CodeListId, dictionary.CodeListUniqueId, dictionary.DictionaryId, dictionary.DictionaryUniqueId));
            Assert.Empty(db.Queryable<Term>().Where(term => term.ProjectId == 1).ToList());
            Assert.Single(db.Queryable<Term>().Where(term => term.Id == foreignTermId).ToList());
            Assert.Equal(2, db.Queryable<CodeList>().Count());
            Assert.Equal(1, db.Queryable<Issue>().Count(issue => issue.EntityType == nameof(CodeListDto) && issue.ProjectId == 2));
            Assert.Equal(1, db.Queryable<Issue>().Count(issue => issue.EntityType == nameof(TermDto) && issue.ProjectId == 2));
            Assert.Single(lookup.RefreshedKinds, kind => kind == LookupKind.CodeList);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DatasetBatchDelete_RollsBackAllChunksAfterLaterChunkFails()
    {
        var directory = Directory.CreateTempSubdirectory("patches-batch-delete-rollback-");
        try
        {
            using var db = CreateDb(directory.FullName);
            db.CodeFirst.InitTables(typeof(Dataset), typeof(Variable), typeof(ValueLevel), typeof(WhereClause), typeof(Issue));
            db.Insertable(Enumerable.Range(1, 201).Select(index => new Dataset
            {
                ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, Name = $"ROLLBACK{index}"
            }).ToArray()).ExecuteCommand();
            var datasets = db.Queryable<Dataset>().OrderBy(dataset => dataset.Id).ToList();
            var first = datasets[0];
            var last = datasets[^1];
            var variableId = db.Insertable(new Variable { ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, DatasetId = first.Id }).ExecuteReturnIdentity();
            var valueLevelId = db.Insertable(new ValueLevel { ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, DatasetId = first.Id }).ExecuteReturnIdentity();
            db.Insertable(new WhereClause { ValueLevelId = valueLevelId, VariableId = variableId }).ExecuteCommand();
            db.Insertable(new[]
            {
                CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(DatasetDto), first.Id),
                CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(VariableDto), variableId),
                CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(ValueLevelDto), valueLevelId)
            }).ExecuteCommand();
            await db.AsTenant().GetConnection("project").Ado.ExecuteCommandAsync($"""
                CREATE TRIGGER FailLateDatasetDelete BEFORE DELETE ON [Dataset]
                WHEN OLD.Id = {last.Id}
                BEGIN SELECT RAISE(ABORT, 'intentional batch failure'); END;
                """);
            var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
            var service = new DatasetService(db, new IssueService(db), project, new NoOpLookupStore());
            var request = datasets.Select(dataset => new DatasetDto
            {
                Id = dataset.Id, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
            }).ToList();

            await Assert.ThrowsAnyAsync<Exception>(() => service.DeleteDatasetsAsync(request));
            Assert.Equal(201, db.Queryable<Dataset>().Count(dataset => dataset.ProjectId == 1));
            Assert.Single(db.Queryable<Variable>().Where(variable => variable.Id == variableId).ToList());
            Assert.Single(db.Queryable<ValueLevel>().Where(valueLevel => valueLevel.Id == valueLevelId).ToList());
            Assert.Single(db.Queryable<WhereClause>().Where(whereClause => whereClause.ValueLevelId == valueLevelId).ToList());
            Assert.Equal(3, db.Queryable<Issue>().Count());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task MetadataBatchDocumentSaveAndDeleteAreAtomicAcrossPagesAndRefreshOnce()
    {
        using var db = CreateDeletionDb("Data Source=:memory:", isAutoCloseConnection: false);
        var project = db.GetConnection("project");
        project.CodeFirst.InitTables<Document, Comment, Method>();
        var context = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
        var lookup = new NoOpLookupStore();
        var service = new DocumentService(db, context, lookup);
        var oldId = project.Insertable(new Document { ProjectId = 1, UniqueId = "OLD", Title = "old", Href = "old.pdf" }).ExecuteReturnIdentity();
        project.Deleteable<Document>().Where(d => d.Id == oldId).ExecuteCommand();
        var docs = Enumerable.Range(1, 501).Select(i => new DocumentDto
        {
            UniqueId = $"DOC{i}", Title = $"文件 '{i}'", Href = $"a/{i}.pdf"
        }).ToList();
        project.Ado.ExecuteCommand("""
            CREATE TRIGGER reject_last BEFORE INSERT ON [Document] WHEN NEW.UniqueId = 'DOC501'
            BEGIN SELECT RAISE(ABORT, 'last page rejected'); END
            """);
        var error = await Assert.ThrowsAnyAsync<Exception>(() => service.SaveDocumentsAsync(docs));
        Assert.Contains("last page rejected", error.ToString());
        Assert.Empty(lookup.RefreshedKinds);
        Assert.Equal(0, project.Queryable<Document>().Count());
        Assert.All(docs, dto => Assert.Equal((0, 0), (dto.Id, dto.ProjectId)));
        project.Ado.ExecuteCommand("DROP TRIGGER reject_last");
        Assert.Equal(501, await service.SaveDocumentsAsync([.. docs, docs[0]]));
        Assert.Equal(LookupKind.Document, Assert.Single(lookup.RefreshedKinds));
        Assert.All(docs, dto => Assert.True(dto.Id > oldId && dto.ProjectId == 1));
        Assert.Equal(docs.Select(d => (d.Id, d.Title)), project.Queryable<Document>().OrderBy(d => d.Id).ToList().Select(d => (d.Id, d.Title)));

        var first = docs[0];
        var last = docs[^1];
        var foreignId = project.Insertable(new Document { ProjectId = 2, UniqueId = "OTHER", Title = "other", Href = "other.pdf" }).ExecuteReturnIdentity();
        project.Insertable(new Comment { ProjectId = 1, DocumentId = first.Id, DocumentUniqueId = first.UniqueId, Pages = "1" }).ExecuteCommand();
        project.Insertable(new Comment { ProjectId = 2, DocumentId = first.Id, DocumentUniqueId = first.UniqueId, Pages = "2" }).ExecuteCommand();
        project.Insertable(new Method { ProjectId = 1, DocumentId = last.Id, DocumentUniqueId = last.UniqueId, Pages = "3" }).ExecuteCommand();
        lookup.RefreshedKinds.Clear();
        project.Ado.ExecuteCommand("""
            CREATE TRIGGER reject_delete BEFORE DELETE ON [Document] WHEN OLD.UniqueId = 'DOC501'
            BEGIN SELECT RAISE(ABORT, 'last delete rejected'); END
            """);
        var failed = await Assert.ThrowsAnyAsync<Exception>(() => service.DeleteDocumentsAsync(docs));
        Assert.Contains("last delete rejected", failed.ToString());
        Assert.Empty(lookup.RefreshedKinds);
        Assert.Equal(502, project.Queryable<Document>().Count());
        Assert.Equal(first.Id, project.Queryable<Comment>().Single(x => x.ProjectId == 1).DocumentId);
        Assert.Equal(last.Id, project.Queryable<Method>().Single().DocumentId);
        project.Ado.ExecuteCommand("DROP TRIGGER reject_delete");
        Assert.Equal(501, await service.DeleteDocumentsAsync([.. docs, first, new DocumentDto { Id = foreignId, ProjectId = 1 }]));
        Assert.Equal(LookupKind.Document, Assert.Single(lookup.RefreshedKinds));
        Assert.Equal(foreignId, project.Queryable<Document>().Single().Id);
        var comment = project.Queryable<Comment>().Single(x => x.ProjectId == 1);
        var method = project.Queryable<Method>().Single();
        Assert.Equal((0, "", ""), (comment.DocumentId, comment.DocumentUniqueId, comment.Pages));
        Assert.Equal((0, "", ""), (method.DocumentId, method.DocumentUniqueId, method.Pages));
        Assert.Equal("2", project.Queryable<Comment>().Single(x => x.ProjectId == 2).Pages);
        Assert.Equal(0, await service.DeleteDocumentsAsync(docs));
        Assert.Single(lookup.RefreshedKinds);
    }

    [Fact]
    public async Task MetadataBatchUpdateLooksUpEachRowByPrimaryKeyWithProjectIndexes()
    {
        using var db = CreateDeletionDb("Data Source=:memory:", isAutoCloseConnection: false);
        var project = db.GetConnection("project");
        project.CodeFirst.InitTables<Variable, ValueLevel, WhereClause>();
        project.Ado.ExecuteCommand("PRAGMA user_version = 4");
        App.EnsureProjectSchema(project);
        var context = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
        var variables = new VariableService(db, context);
        var levels = new ValueLevelService(db, new IssueService(db), context);
        var variable = new VariableDto { VariableName = "VAR" };
        var level = new ValueLevelDto { WhereClauses = [new WhereClauseDto { Variable = "VAR" }] };
        await variables.SaveVariablesAsync([variable]);
        await levels.SaveValueLevelsAsync([level]);

        var updates = new List<(string Sql, SugarParameter[] Parameters)>();
        project.Aop.OnLogExecuting = (sql, parameters) =>
        {
            if (sql.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase))
                updates.Add((sql, parameters));
        };
        variable.Label = "updated";
        level.Label = "updated";
        level.WhereClauses![0].Values = "updated";
        await variables.SaveVariablesAsync([variable]);
        await levels.SaveValueLevelsAsync([level]);

        Assert.Equal(3, updates.Count);
        foreach (var (sql, parameters) in updates)
        {
            var plan = project.Ado.GetDataTable("EXPLAIN QUERY PLAN " + sql, parameters);
            var details = string.Join("; ", plan.Rows.Cast<System.Data.DataRow>().Select(row => row["detail"]));
            Assert.True(details.Contains("USING INTEGER PRIMARY KEY", StringComparison.OrdinalIgnoreCase),
                $"{sql.Split(' ')[1]}: {details}");
        }
    }

    [Fact]
    public async Task MetadataBatchSingleDeletesPreserveScopesReferencesAndLookupBehavior()
    {
        using var db = CreateDeletionDb("Data Source=:memory:", isAutoCloseConnection: false);
        var project = db.GetConnection("project");
        project.CodeFirst.InitTables(typeof(Dataset), typeof(Variable), typeof(ValueLevel), typeof(WhereClause),
            typeof(Issue), typeof(Comment), typeof(DictionaryEntity), typeof(Method), typeof(CodeList), typeof(Term));
        var context = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };
        var lookup = new NoOpLookupStore();
        var issues = new IssueService(db);
        var variables = new VariableService(db, context);
        var methods = new MethodService(db, issues, context, lookup, variables);
        var dictionaries = new DictionaryService(db, context, issues, lookup);
        var comments = new CommentService(db, issues, context, lookup);
        var datasets = new DatasetService(db, issues, context, lookup);
        var codeLists = new CodeListService(db, issues, context, lookup);
        var terms = new TermService(db, issues, context);
        var levels = new ValueLevelService(db, issues, context);
        var method = new MethodDto { UniqueId = "M1", Name = "method", ExpressionCode = "a = b", IsUniqueIdDuplicate = true };
        var dictionary = new DictionaryDto { UniqueId = "D1", Name = "dict", DictionaryName = "test", Version = "1", DataType = "text" };
        var comment = new CommentDto { UniqueId = "C1", Description = "初始", Pages = "1" };
        Assert.Equal(1, await methods.SaveMethodsAsync([method]));
        Assert.Equal(1, await dictionaries.SaveDictionariesAsync([dictionary]));
        Assert.Equal(1, await comments.SaveCommentsAsync([comment]));
        Assert.True(project.Queryable<Method>().Single().IsUniqueIdDuplicate);
        Assert.Equal("a = b", project.Queryable<Method>().Single().ExpressionCode);
        Assert.Equal("1", project.Queryable<DictionaryEntity>().Single().Version);
        Assert.Equal("初始", project.Queryable<Comment>().Single().Description);
        Assert.Equal(new[] { LookupKind.Method, LookupKind.Dictionary, LookupKind.Comment }, lookup.RefreshedKinds);
        lookup.RefreshedKinds.Clear();

        var id = project.Insertable(new Dataset { Name = "DS", ProjectId = 1 }).ExecuteReturnIdentity();
        var foreignId = project.Insertable(new Dataset { Name = "OTHER", ProjectId = 2 }).ExecuteReturnIdentity();
        var clId = project.Insertable(new CodeList { ProjectId = 1, UniqueId = "CL" }).ExecuteReturnIdentity();
        var row = new VariableDto
        {
            VariableName = "VAR", DatasetId = id, MethodId = method.Id, DictionaryId = dictionary.Id,
            CommentId = comment.Id, CommentUniqueId = comment.UniqueId, CodeListId = clId
        };
        await variables.SaveVariablesAsync([row]);
        var otherType = project.Insertable(new Variable
        {
            ProjectId = 1, DatasetId = id, CdiscDataType = CdiscDataType.Adam, CommentId = comment.Id
        }).ExecuteReturnIdentity();
        var level = new ValueLevelDto { DatasetId = id, WhereClauses = [new WhereClauseDto { Variable = "VAR" }] };
        Assert.True(await levels.SaveValueLevelsAsync([level]));
        var term = new TermDto { Name = "term", CodeListId = clId };
        Assert.Equal(1, await terms.SaveTermsAsync([term]));
        project.Insertable(new[]
        {
            CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(VariableDto), row.Id),
            CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(ValueLevelDto), level.Id),
            CreateDeletionIssue(1, CdiscDataType.Sdtm, nameof(TermDto), term.Id)
        }).ExecuteCommand();

        Assert.False(await datasets.DeleteDatasetAsync(new DatasetDto { Id = foreignId, ProjectId = 1 }));
        Assert.Equal(0, await variables.DeleteVariableAsync(new VariableDto { Id = otherType, ProjectId = 1 }));
        Assert.Equal(1, await methods.DeleteMethodAsync(method, clearReferences: false));
        Assert.Equal(0, await methods.DeleteMethodAsync(method));
        Assert.Equal(method.Id, Assert.Single(lookup.RemovedMethodIds));
        Assert.Empty(lookup.RefreshedKinds);
        Assert.Equal(1, await dictionaries.DeleteDictionaryAsync(dictionary, clearReferences: false));
        Assert.Equal(1, await comments.DeleteCommentAsync(new Comment { ProjectId = 1, Id = comment.Id }));
        Assert.Equal(1, await terms.DeleteTermAsync(term));
        Assert.False(project.Queryable<Issue>().Any(x => x.EntityType == nameof(TermDto)));
        Assert.True(await codeLists.DeleteCodeListAsync(new CodeListDto { Id = clId, ProjectId = 1 }, clearReferences: false));
        var persisted = project.Queryable<Variable>().Single(x => x.Id == row.Id);
        Assert.Equal((method.Id, dictionary.Id, clId, 0, ""),
            (persisted.MethodId, persisted.DictionaryId, persisted.CodeListId, persisted.CommentId, persisted.CommentUniqueId));
        Assert.Equal(1, await levels.DeleteValueLevelAsync(level));
        Assert.Empty(project.Queryable<WhereClause>().ToList());
        Assert.Equal(1, await variables.DeleteVariableAsync(row));
        Assert.Empty(project.Queryable<Issue>().ToList());
        Assert.True(await datasets.DeleteDatasetAsync(new DatasetDto { Id = id, ProjectId = 1 }));
        Assert.Equal(foreignId, project.Queryable<Dataset>().Single().Id);
        var remaining = project.Queryable<Variable>().Single();
        Assert.Equal((otherType, comment.Id), (remaining.Id, remaining.CommentId));
        Assert.Equal(new[] { LookupKind.Dictionary, LookupKind.Comment, LookupKind.CodeList, LookupKind.Dataset }, lookup.RefreshedKinds);
    }

    [Fact]
    public async Task MetadataBatchConcurrentDocumentWritersReturnTheirOwnIds()
    {
        var directory = Directory.CreateTempSubdirectory("patches-batch-writers-");
        try
        {
            var connection = $"Data Source={Path.Combine(directory.FullName, "project.db")};Pooling=False;Default Timeout=10";
            using var db = CreateDeletionDb(connection);
            var project = db.GetConnection("project");
            project.CodeFirst.InitTables<Document>();
            var context = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<List<DocumentDto>> SaveAsync(string prefix)
            {
                using var writer = CreateDeletionDb(connection);
                var service = new DocumentService(writer, context, new NoOpLookupStore());
                var docs = Enumerable.Range(1, 501).Select(i => new DocumentDto
                {
                    UniqueId = $"{prefix}{i}", Title = $"{prefix} {i}", Href = $"{prefix}/{i}.pdf"
                }).ToList();
                await start.Task;
                Assert.Equal(docs.Count, await service.SaveDocumentsAsync(docs));
                return docs;
            }

            var writers = new[] { SaveAsync("A"), SaveAsync("B") };
            start.SetResult();
            var saved = (await Task.WhenAll(writers)).SelectMany(rows => rows).ToList();
            var byId = project.Queryable<Document>().ToList().ToDictionary(row => row.Id);
            Assert.Equal(1002, byId.Count);
            Assert.Equal(1002, saved.Select(row => row.Id).Distinct().Count());
            Assert.All(saved, row => Assert.Equal(row.UniqueId, byId[row.Id].UniqueId));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ReferenceDeletionBatch_ReusesMemoryProjectScopeAndRollsBack()
    {
        using var db = CreateDeletionDb(
            $"Data Source=reference-delete-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False",
            isAutoCloseConnection: false);
        var projectScope = db.AsTenant().GetConnectionScope("project");
        await projectScope.Ado.ExecuteCommandAsync("CREATE TABLE [Probe] ([Id] INTEGER PRIMARY KEY)");
        await projectScope.Ado.ExecuteCommandAsync("INSERT INTO [Probe] ([Id]) VALUES (1)");

        // GetConnectionScope may wrap the same connection in a different SqlSugarScopeProvider.
        var connection = projectScope.Ado.Connection;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ReferenceDeletionBatch.ExecuteInProjectTransactionAsync<int>(db, async transactionDb =>
        {
            Assert.Same(connection, transactionDb.Ado.Connection);
            var transaction = transactionDb.Ado.Transaction;
            Assert.NotNull(transaction);
            Assert.Same(connection, transaction.Connection);
            Assert.Equal(1, await transactionDb.Ado.ExecuteCommandAsync("DELETE FROM [Probe]"));
            await Task.Yield();
            Assert.Same(transaction, transactionDb.Ado.Transaction);
            Assert.Equal(0, await transactionDb.Ado.GetIntAsync("SELECT COUNT(*) FROM [Probe]"));
            throw new InvalidOperationException("rollback probe");
        }));

        Assert.Equal("rollback probe", error.Message);
        Assert.Null(projectScope.Ado.Transaction);
        Assert.Equal(1, await projectScope.Ado.GetIntAsync("SELECT COUNT(*) FROM [Probe]"));
    }

    private static AotSqlSugarScope CreateDeletionDb(string connectionString,
        Action<string, SugarParameter[]>? onLogExecuting = null, bool isAutoCloseConnection = true) =>
        new([
            new ConnectionConfig
            {
                ConfigId = "project",
                DbType = DbType.Sqlite,
                ConnectionString = connectionString,
                IsAutoCloseConnection = isAutoCloseConnection
            }
        ], client =>
        {
            if (onLogExecuting != null)
                client.Aop.OnLogExecuting = onLogExecuting;
        });

    private static Issue CreateDeletionIssue(int projectId, CdiscDataType dataType, string entityType, int entityId) => new()
    {
        ProjectId = projectId,
        CdiscDataType = dataType,
        EntityType = entityType,
        EntityId = entityId,
        PropertyName = "DeleteProbe",
        ErrorMessage = "Delete scope probe",
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    private sealed class NoOpLookupStore : ILookupStore
    {
        public List<LookupKind> RefreshedKinds { get; } = [];
        public IObservable<DynamicData.IChangeSet<Comment, int>> Comments => throw new NotSupportedException();
        public IObservable<DynamicData.IChangeSet<Method, int>> Methods => throw new NotSupportedException();
        public IObservable<DynamicData.IChangeSet<CodeList, int>> CodeLists => throw new NotSupportedException();
        public IObservable<DynamicData.IChangeSet<DictionaryEntity, int>> Dictionaries => throw new NotSupportedException();
        public IObservable<DynamicData.IChangeSet<Dataset, int>> Datasets => throw new NotSupportedException();
        public IObservable<DynamicData.IChangeSet<Document, int>> Documents => throw new NotSupportedException();
        public System.Collections.Frozen.FrozenDictionary<string, Comment> CommentsByUniqueId => System.Collections.Frozen.FrozenDictionary<string, Comment>.Empty;
        public System.Collections.Frozen.FrozenDictionary<string, Method> MethodsByUniqueId => System.Collections.Frozen.FrozenDictionary<string, Method>.Empty;
        public System.Collections.Frozen.FrozenDictionary<string, CodeList> CodeListsByUniqueId => System.Collections.Frozen.FrozenDictionary<string, CodeList>.Empty;
        public System.Collections.Frozen.FrozenDictionary<string, DictionaryEntity> DictionariesByUniqueId => System.Collections.Frozen.FrozenDictionary<string, DictionaryEntity>.Empty;
        public System.Collections.Frozen.FrozenDictionary<string, Document> DocumentsByUniqueId => System.Collections.Frozen.FrozenDictionary<string, Document>.Empty;
        public Task RefreshAsync(LookupKind kind)
        {
            RefreshedKinds.Add(kind);
            return Task.CompletedTask;
        }
        public Task RefreshAllAsync() => Task.CompletedTask;
        public void UpsertMethod(Method method) { }
        public List<int> RemovedMethodIds { get; } = [];
        public void RemoveMethod(int methodId) => RemovedMethodIds.Add(methodId);
    }

    private static IEnumerable<string> Messages(BaseDto dto, string property) =>
        dto.GetErrors(property).Cast<DataGridValidationResult>().Select(error => error.Message);

    private static async Task EditAndWaitForValidationAsync(BaseDto dto, string property, Action edit)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnErrorsChanged(object? sender, System.ComponentModel.DataErrorsChangedEventArgs args)
        {
            if (args.PropertyName == property)
                completion.TrySetResult();
        }

        dto.ErrorsChanged += OnErrorsChanged;
        try
        {
            edit();
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            dto.ErrorsChanged -= OnErrorsChanged;
        }
    }

    private static ComboBox FindTerminologyEditor(CodeListDialog view) =>
        Assert.Single(view.GetVisualDescendants().OfType<ComboBox>(), editor => AutomationProperties.GetName(editor) == "Terminology");

    private static SqlSugarScope CreateDb(string directory, string? settingDbPath = null)
    {
        settingDbPath ??= Path.Combine(AppContext.BaseDirectory, "Assets", "cdisc_setting.db");
        return new SqlSugarScope([
            new ConnectionConfig
            {
                ConfigId = "project",
                DbType = DbType.Sqlite,
                ConnectionString = $"Data Source={Path.Combine(directory, "project.db")};Pooling=False",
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
    }

    private static ServiceProvider BuildServices(SqlSugarScope db, ICurrentProjectService project)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISqlSugarClient>(db);
        services.AddSingleton(db);
        services.AddSingleton(project);
        services.AddSingleton<IIssueService>(_ => new IssueService(db));
        services.AddSingleton<ILookupStore>(sp => new LookupStore(sp, project));
        services.AddSingleton<IVariableService>(sp => new VariableService(db, project));
        services.AddSingleton<ICodeListService>(sp => new CodeListService(db, sp.GetRequiredService<IIssueService>(), project, sp.GetRequiredService<ILookupStore>()));
        services.AddSingleton<ICommentService>(sp => new CommentService(db, sp.GetRequiredService<IIssueService>(), project, sp.GetRequiredService<ILookupStore>()));
        services.AddSingleton<IDictionaryService>(sp => new DictionaryService(db, project, sp.GetRequiredService<IIssueService>(), sp.GetRequiredService<ILookupStore>()));
        services.AddSingleton<IDocumentService>(sp => new DocumentService(db, project, sp.GetRequiredService<ILookupStore>()));
        services.AddSingleton<IMethodService>(sp => new MethodService(db, sp.GetRequiredService<IIssueService>(), project, sp.GetRequiredService<ILookupStore>(), sp.GetRequiredService<IVariableService>()));
        services.AddSingleton<ITermService>(sp => new TermService(db, sp.GetRequiredService<IIssueService>(), project));
        return services.BuildServiceProvider();
    }

    private static Form VisibleForm(Control view) =>
        Assert.Single(view.GetVisualDescendants().OfType<Form>(), form => form.IsEffectivelyVisible);

    private static IEnumerable<FormItem> VisibleFields(Form form) =>
        form.GetVisualDescendants().OfType<FormItem>().Where(item => item.FieldName is not null && item.IsEffectivelyVisible);

    private static Control FormInput(Form form, string name) =>
        Assert.IsAssignableFrom<Control>(Assert.Single(VisibleFields(form), item => item.FieldName == name).Content);

    private static double AssertFormColumnsAligned(Form form, int fieldCount)
    {
        var items = VisibleFields(form).ToArray();
        Assert.Equal(fieldCount, items.Length);
        var first = Measure(items[0]);
        foreach (var item in items.Skip(1))
        {
            var (label, input) = Measure(item);
            Assert.True(Math.Abs(label - first.Label) <= 1, $"{item.FieldName} label ends at {label}, expected {first.Label}.");
            Assert.True(Math.Abs(input - first.Input) <= 1, $"{item.FieldName} input starts at {input}, expected {first.Input}.");
        }
        return first.Input;

        (double Label, double Input) Measure(FormItem item)
        {
            var label = Assert.Single(item.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>(), block => block.Name == "PART_Colon");
            var input = Assert.IsAssignableFrom<Control>(item.Content);
            Assert.True(input.Bounds.Width > 0 && input.Bounds.Height > 0);
            var labelX = Assert.NotNull(label.TranslatePoint(new Point(label.Bounds.Width, 0), form)).X;
            var inputX = Assert.NotNull(input.TranslatePoint(new Point(), form)).X;
            Assert.True(labelX <= inputX && inputX + input.Bounds.Width <= form.Bounds.Width + 1,
                $"{item.FieldName} input overflows the form: label ends at {labelX}, input spans {inputX} to {inputX + input.Bounds.Width}, form width is {form.Bounds.Width}.");
            return (labelX, inputX);
        }
    }

    private static void SubmitForm(Form form) =>
        Assert.Single(form.GetVisualDescendants().OfType<SubmitButton>()).RaiseEvent(new RoutedEventArgs(SubmitButton.SubmitEvent));

    private static Window CreateWindow(Control content)
    {
        var window = new Window { Width = 1000, Height = 500 };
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
}

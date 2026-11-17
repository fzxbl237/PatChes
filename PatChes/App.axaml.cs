using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using AtomUI;
using AtomUI.Controls;
using AtomUI.Desktop.Controls;
using AtomUI.Theme;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Navigation;
using PatChes.Models.Settings;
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
using FluentValidation;
using LiteDB;
using Mapster;
using MapsterMapper;
using AsyncNavigation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Avalonia;
using AtomUI.Localization;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Validator.Define;
using DbType = System.Data.DbType;
using VariableCodeList = PatChes.Models.Settings.VariableCodeList;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes;

public partial class App : Application
{
    public override void Initialize()
    {
        base.Initialize();
        AvaloniaXamlLoader.Load(this);
    }

    private static void RegisterDialog<TView, TViewModel>(IServiceCollection services, string name)
        where TView : Avalonia.Controls.Control
        where TViewModel : class
    {
        services.AddTransient<TView>();
        services.AddTransient<TViewModel>();
        services.AddKeyedTransient<Avalonia.Controls.Control>(name, (serviceProvider, _) =>
        {
            var view = serviceProvider.GetRequiredService<TView>();
            view.DataContext = serviceProvider.GetRequiredService<TViewModel>();
            return view;
        });
    }

    private static readonly string[] DatabaseFileNames =
    [
        "PatChes.db",
        "cdisc_setting.db",
        "cdisc_files.db"
    ];

    private static string GetUserDataDirectory()
    {
        return System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "PatChes");
    }

    private static string GetDatabasePath(string databaseFileName)
    {
        return System.IO.Path.Combine(GetUserDataDirectory(), databaseFileName);
    }

    private static void MigrateDatabasesToUserDirectory()
    {
        var userDataDirectory = GetUserDataDirectory();
        System.IO.Directory.CreateDirectory(userDataDirectory);

        foreach (var databaseFileName in DatabaseFileNames)
        {
            var destinationPath = System.IO.Path.Combine(userDataDirectory, databaseFileName);
            if (System.IO.File.Exists(destinationPath))
                continue;

            var sourcePath = FindLegacyDatabasePath(databaseFileName);
            if (sourcePath == null)
                continue;

            try
            {
                System.IO.File.Move(sourcePath, destinationPath);
                MoveDatabaseSidecar(sourcePath, destinationPath, "-wal");
                MoveDatabaseSidecar(sourcePath, destinationPath, "-shm");
                MoveDatabaseSidecar(sourcePath, destinationPath, "-journal");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(
                    $"无法将数据库迁移到用户数据目录：{destinationPath}", ex);
            }
        }
    }

    private static string? FindLegacyDatabasePath(string databaseFileName)
    {
        var candidates = new[]
        {
            System.IO.Path.Combine(AppContext.BaseDirectory, databaseFileName),
            System.IO.Path.Combine(Environment.CurrentDirectory, databaseFileName)
        }
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Where(System.IO.File.Exists)
        .ToList();

        if (databaseFileName == "cdisc_files.db")
        {
            var projectFilesDatabase = candidates.FirstOrDefault(HasProjectFiles);
            if (projectFilesDatabase != null)
                return projectFilesDatabase;
        }

        return candidates.FirstOrDefault();
    }

    private static bool HasProjectFiles(string databasePath)
    {
        try
        {
            using var database = new LiteDatabase($"Filename={databasePath};Connection=shared");
            return database.GetCollection<ProjectFile>("project_files").Count() > 0;
        }
        catch
        {
            return false;
        }
    }

    private static void MoveDatabaseSidecar(string sourcePath, string destinationPath, string suffix)
    {
        var sourceSidecarPath = sourcePath + suffix;
        var destinationSidecarPath = destinationPath + suffix;
        if (System.IO.File.Exists(sourceSidecarPath) && !System.IO.File.Exists(destinationSidecarPath))
            System.IO.File.Move(sourceSidecarPath, destinationSidecarPath);
    }

    private static void EnsureDocumentDuplicateColumns(ISqlSugarClient sqlSugar)
    {
        var maintenance = sqlSugar.DbMaintenance;
        if (!maintenance.IsAnyColumn("Document", "IsUniqueIdDuplicate", false))
            sqlSugar.Ado.ExecuteCommand("ALTER TABLE Document ADD COLUMN IsUniqueIdDuplicate INTEGER NOT NULL DEFAULT 0");
        if (!maintenance.IsAnyColumn("Document", "IsTitleDuplicate", false))
            sqlSugar.Ado.ExecuteCommand("ALTER TABLE Document ADD COLUMN IsTitleDuplicate INTEGER NOT NULL DEFAULT 0");
        if (!maintenance.IsAnyColumn("Document", "IsHrefDuplicate", false))
            sqlSugar.Ado.ExecuteCommand("ALTER TABLE Document ADD COLUMN IsHrefDuplicate INTEGER NOT NULL DEFAULT 0");
    }

    private static void SeedTemplateDocuments(ISqlSugarClient settingDb)
    {
        if (settingDb.Queryable<TemplateDocument>().Any())
            return;

        settingDb.Insertable(new List<TemplateDocument>
        {
            new()
            {
                UniqueId = "acrf",
                Title = "Annotated CRF",
                Href = "acrf.pdf",
                CdiscDataType = CdiscDataType.Sdtm
            },
            new()
            {
                UniqueId = "cSDRG",
                Title = "Study Data Reviewer's Guide",
                Href = "csdrg.pdf",
                CdiscDataType = CdiscDataType.Sdtm
            }
        }).ExecuteCommand();
    }

    private static void SeedDefineXmlTerminology(ISqlSugarClient settingDb)
    {
        if (settingDb.Queryable<DefineXmlTerminology>().Any())
            return;

        var path = Path.Combine(
            AppContext.BaseDirectory,
            "Assets",
            "DefineXmlTerminology",
            "Define-XML Terminology.odm.xml");
        if (!File.Exists(path))
            return;

        XNamespace odm = "http://www.cdisc.org/ns/odm/v1.3";
        var terms = new List<DefineXmlTerminology>();
        foreach (var codeList in XDocument.Load(path).Descendants(odm + "CodeList"))
        {
            var codeListRef = codeList.Attribute("OID")?.Value;
            if (string.IsNullOrWhiteSpace(codeListRef))
                continue;

            foreach (var item in codeList.Elements(odm + "EnumeratedItem")
                         .Concat(codeList.Elements(odm + "CodeListItem")))
            {
                var codeValue = item.Attribute("CodedValue")?.Value;
                if (string.IsNullOrWhiteSpace(codeValue))
                    continue;

                terms.Add(new DefineXmlTerminology
                {
                    CodeListRef = codeListRef,
                    CodeValue = codeValue,
                    Code = item.Element(odm + "Alias")?.Attribute("Name")?.Value,
                    DecodedValue = item.Element(odm + "Decode")?.Element(odm + "TranslatedText")?.Value
                });
            }
        }

        if (terms.Count > 0)
            settingDb.Insertable(terms).ExecuteCommand();
    }

    private static void SeedTemplateMethods(ISqlSugarClient settingDb)
    {
        var legacyMethods = settingDb.Queryable<TemplateMethod>()
            .Where(method => method.Type == "Computation" && method.ExpressionContext != null)
            .ToList()
            .Where(method => string.Equals(method.ExpressionContext, method.Description, StringComparison.Ordinal))
            .ToList();
        if (legacyMethods.Count > 0)
        {
            foreach (var method in legacyMethods)
                method.ExpressionContext = null;
            settingDb.Updateable(legacyMethods).ExecuteCommand();
        }

        var existingKeys = settingDb.Queryable<TemplateMethod>()
            .Select(method => new { method.CdiscDataType, method.UniqueId })
            .ToList()
            .Where(method => !string.IsNullOrWhiteSpace(method.UniqueId))
            .Select(method => $"{method.CdiscDataType}\u001f{method.UniqueId}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var templateMethods = new List<TemplateMethod>();
        var variables = settingDb.Queryable<VariableTemplate>()
            .Where(variable => variable.DatasetName != null && variable.VariableName != null)
            .ToList();

        foreach (var variable in variables)
        {
            if (string.IsNullOrWhiteSpace(variable.DatasetName) || string.IsNullOrWhiteSpace(variable.VariableName))
                continue;

            var suffix = variable.VariableName switch
            {
                var name when string.Equals(name, variable.DatasetName + "ENDY", StringComparison.OrdinalIgnoreCase) => "ENDY",
                var name when string.Equals(name, variable.DatasetName + "STDY", StringComparison.OrdinalIgnoreCase) => "STDY",
                var name when string.Equals(name, variable.DatasetName + "DY", StringComparison.OrdinalIgnoreCase) => "DY",
                _ => null
            };

            if (suffix == null)
                continue;

            var prefix = suffix switch
            {
                "ENDY" => variable.DatasetName + "EN",
                "STDY" => variable.DatasetName + "ST",
                _ => variable.DatasetName
            };
            var uniqueId = variable.VariableName;
            var key = $"{variable.CdiscDataType}\u001f{uniqueId}";
            if (existingKeys.Contains(key) || !existingKeys.Add(key))
                continue;

            var expression =
                $"{prefix}DY = {prefix}DTC-RFSTDTC+1 if {prefix}DTC is on or after RFSTDTC. " +
                $"{prefix}DTC - RFSTDTC if {prefix}DTC precedes RFSTDTC.";

            templateMethods.Add(new TemplateMethod
            {
                UniqueId = uniqueId,
                Name = $"Algorithm to derive {uniqueId}",
                Type = "Computation",
                Description = expression,
                ExpressionContext = null,
                ExpressionCode = null,
                CdiscDataType = variable.CdiscDataType
            });
        }

        if (templateMethods.Count > 0)
            settingDb.Insertable(templateMethods).ExecuteCommand();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        MigrateDatabasesToUserDirectory();

        var services = new ServiceCollection();
        services.AddNavigationSupport(new NavigationOptions
            {
                LoadingIndicatorDelay = TimeSpan.Zero
            })
            .RegisterInnerIndicatorProvider<DefineNavigationIndicatorProvider>()
            .AddSingleton<MainWindowViewModel>()
            .RegisterNavigation<ProjectView, ProjectViewModel>("Projects")
            .RegisterNavigation<SdtmDefineView, SdtmDefineViewModel>("SdtmDefine")
            .RegisterNavigation<FileView, FileViewModel>("Files")
            .RegisterNavigation<XptView, XptViewModel>("Xpt")
            .RegisterNavigation<CommentsView, CommentsViewModel>("Comments")
            .RegisterNavigation<DocumentsView, DocumentsViewModel>("Documents")
            .RegisterNavigation<MethodsView, MethodsViewModel>("Methods")
            .RegisterNavigation<ValueLevelsView, ValueLevelsViewModel>("ValueLevels")
            .RegisterNavigation<CodeListsView, CodeListsViewModel>("CodeLists")
            .RegisterNavigation<TermsView, TermsViewModel>("Terms")
            .RegisterNavigation<VariablesView, VariablesViewModel>("Variables")
            .RegisterNavigation<DatasetsView, DatasetsViewModel>("Datasets")
            .RegisterNavigation<DictionariesView, DictionariesViewModel>("Dictionaries")
            .RegisterNavigation<IssuesView, IssuesViewModel>("Issues")
            .RegisterNavigation<DefineIssuesView, DefineIssuesViewModel>("Define Issues")
            .AddSingleton<IDialogHostService, DialogHostService>()
            .AddSingleton<PatChes.Services.IDialogService, PatChes.Services.DialogService>();

        RegisterDialog<ProjectDialog, EditProjectViewModel>(services, "ProjectDialog");
        RegisterDialog<ImportSettingDatasetsDialog, ImportSettingDatasetsViewModel>(services, "ImportSettingDatasetsDialog");
        RegisterDialog<ImportSettingDocumentsDialog, ImportSettingDocumentsViewModel>(services, "ImportSettingDocumentsDialog");
        RegisterDialog<ImportSettingVariablesDialog, ImportSettingVariablesViewModel>(services, "ImportSettingVariablesDialog");
        RegisterDialog<CommentDialog, CommentViewModel>(services, "CommentDialog");
        RegisterDialog<DocumentDialog, DocumentViewModel>(services, "DocumentDialog");
        RegisterDialog<DictionaryDialog, DictionaryViewModel>(services, "DictionaryDialog");
        RegisterDialog<MethodDialog, MethodViewModel>(services, "MethodDialog");
        RegisterDialog<AssignVariablesDialog, AssignVariablesViewModel>(services, "AssignVariablesDialog");
        RegisterDialog<AssignCommentVariablesDialog, AssignCommentVariablesViewModel>(services, "AssignCommentVariablesDialog");
        RegisterDialog<AssignValueLevelsDialog, AssignValueLevelsViewModel>(services, "AssignValueLevelsDialog");
        RegisterDialog<AssignCommentValueLevelsDialog, AssignCommentValueLevelsViewModel>(services, "AssignCommentValueLevelsDialog");
        RegisterDialog<BuildValueLevelsDialog, BuildValueLevelsViewModel>(services, "BuildValueLevelsDialog");
        RegisterDialog<WhereClauseEditorDialog, WhereClauseEditorViewModel>(services, "WhereClauseEditorDialog");
        RegisterDialog<VariableDialog, VariableViewModel>(services, "VariableDialog");
        RegisterDialog<DeleteConfirmedDialog, DeleteConfirmedViewModel>(services, "DeleteConfirmedDialog");
        RegisterDialog<EditKeyVariablesDialog, EditKeyVariablesViewModel>(services, "EditKeyVariables");
        RegisterDialog<CodeListDialog, CodeListDialogViewModel>(services, "CodeListDialog");
        RegisterDialog<EditTermsDialog, EditTermsViewModel>(services, "EditTermsDialog");
        RegisterDialog<UnsavedChangesDialog, UnsavedChangesViewModel>(services, "UnsavedChangesDialog");
        RegisterDialog<ConfirmDialog, ConfirmViewModel>(services, "ConfirmDialog");
        RegisterDialog<MergeCodeListsDialog, MergeCodeListsViewModel>(services, "MergeCodeListsDialog");
        RegisterDialog<BatchUpdateVariableDimensionsDialog, BatchUpdateVariableDimensionsViewModel>(services, "BatchUpdateVariableDimensionsDialog");
        RegisterDialog<BatchUpdateVariableHasNoDataDialog, BatchUpdateVariableHasNoDataViewModel>(services, "BatchUpdateVariableHasNoDataDialog");

        var config = new TypeAdapterConfig();
        config.NewConfig<Dataset, Dataset>();
        config.NewConfig<CodeListDto, CodeListDto>().Ignore(d => d.Errors);
        config.NewConfig<CommentDto, CommentDto>().Ignore(d => d.Errors);
        config.NewConfig<DatasetDto, DatasetDto>().Ignore(d => d.Errors);
        config.NewConfig<DictionaryDto, DictionaryDto>().Ignore(d => d.Errors);
        config.NewConfig<DocumentDto, DocumentDto>().Ignore(d => d.Errors);
        config.NewConfig<MethodDto, MethodDto>().Ignore(d => d.Errors);
        config.NewConfig<ProjectDto, ProjectDto>().Ignore(d => d.Errors);
        config.NewConfig<TermDto, TermDto>().Ignore(d => d.Errors);
        config.NewConfig<ValueLevelDto, ValueLevelDto>().Ignore(d => d.Errors);
        config.NewConfig<VariableDto, VariableDto>().Ignore(d => d.Errors);
        services.AddSingleton(config);
        services.AddSingleton<IMapper, Mapper>();
        services.AddSingleton<SqlSugarScope>(_ =>
        {
            var sqlSugar = new SqlSugarScope([
                new ConnectionConfig { ConfigId = "project", DbType = SqlSugar.DbType.Sqlite, ConnectionString = $"DataSource={GetDatabasePath("PatChes.db")};Default Timeout=30;Pooling=True", IsAutoCloseConnection = true, InitKeyType = InitKeyType.Attribute },
                new ConnectionConfig { ConfigId = "setting", DbType = SqlSugar.DbType.Sqlite, ConnectionString = $"DataSource={GetDatabasePath("cdisc_setting.db")};Default Timeout=30;Pooling=True", IsAutoCloseConnection = true }
            ]);
            var sqlSugarProject = sqlSugar.GetConnectionScope("project");
            sqlSugarProject.Ado.ExecuteCommand("PRAGMA journal_mode=WAL");
            sqlSugarProject.CodeFirst.InitTables<Project, Document, Dataset, Variable>();
            sqlSugarProject.CodeFirst.InitTables<CodeList, Term, Comment, Method, ValueLevel>();
            sqlSugarProject.CodeFirst.InitTables<Dictionary, Issue, DefineIssue, WhereClause, DictionaryVersion>();
            var sqlSugarSetting = sqlSugar.GetConnectionScope("setting");
            sqlSugarSetting.Ado.ExecuteCommand("PRAGMA journal_mode=WAL");
            sqlSugarSetting.CodeFirst.InitTables<VariableCodeList, CodeListTerm,
                CodeListReference, DatasetTemplate, VariableTemplate>();
            sqlSugarSetting.CodeFirst.InitTables<TemplateMethod, TemplateDocument, DefineXmlTerminology>();
            SeedTemplateDocuments(sqlSugarSetting);
            SeedTemplateMethods(sqlSugarSetting);
            SeedDefineXmlTerminology(sqlSugarSetting);
            EnsureDocumentDuplicateColumns(sqlSugarProject);
            return sqlSugar;
        });
        services.AddSingleton<ISqlSugarClient>(serviceProvider => serviceProvider.GetRequiredService<SqlSugarScope>());
        var filesDatabasePath = GetDatabasePath("cdisc_files.db");
        services.AddSingleton<ILiteDatabase>(_ => new LiteDatabase($"Filename={filesDatabasePath};Connection=shared"));
        services.AddSingleton<ISdtmXptImportService, SdtmXptImportService>();
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<ICurrentProjectService, CurrentProjectService>();
        services.AddSingleton<ILookupStore, LookupStore>();
        services.AddSingleton<ICommentService, CommentService>();
        services.AddSingleton<IDatasetService, DatasetService>();
        services.AddSingleton<IVariableService, VariableService>();
        services.AddSingleton<ICodeListService, CodeListService>();
        services.AddSingleton<ITermService, TermService>();
        services.AddSingleton<IDocumentService, DocumentService>();
        services.AddSingleton<IMethodService, MethodService>();
        services.AddSingleton<IReferenceDeletionService, ReferenceDeletionService>();
        services.AddSingleton<IProjectService, ProjectService>();
        services.AddSingleton<IValueLevelService, ValueLevelService>();
        services.AddSingleton<IIssueService, IssueService>();
        services.AddSingleton<IDefineIssueService, DefineIssueService>();
        services.AddSingleton<IDictionaryService, DictionaryService>();
        services.AddSingleton<IDefineExcelExportService, DefineExcelExportService>();
        services.AddSingleton<IDefineExcelImportService, DefineExcelImportService>();
        services.AddSingleton<IDefineXmlExportService, DefineXmlExportService>();
        services.AddSingleton<IDefineValidator, DefineValidator>();
        services.AddSingleton<IDefineXmlValidationService, DefineXmlValidationService>();
        services.AddSingleton<IMessageService, MessageService>();
        services.AddSingleton<INotificationService, NotificationService>();
        services.AddTransient<IValidator<ProjectDto>, ProjectValidator>();
        services.AddTransient<IValidator<DatasetDto>, DatasetValidator>();
        services.AddTransient<IValidator<VariableDto>, VariableValidator>();
        services.AddTransient<IValidator<TermDto>, TermValidator>();
        services.AddTransient<IValidator<CommentDto>, CommentValidator>();
        services.AddTransient<IValidator<DocumentDto>, DocumentValidator>();
        services.AddTransient<IValidator<CodeListDto>, CodeListValidator>();
        services.AddTransient<IValidator<MethodDto>, MethodValidator>();
        services.AddTransient<IValidator<ValueLevelDto>, ValueLevelValidator>();
        services.AddTransient<IValidator<DictionaryDto>, DictionaryValidator>();
        services.AddTransient<FormMethodValidator>();
        services.AddTransient<FormValueLevelValidator>();
        services.AddTransient<FormProjectValidator>();
        services.AddTransient<FormDictionaryValidator>();
        services.AddTransient<FormCommentValidator>();
        services.AddTransient<FormDocumentValidator>();

        var serviceProvider = services.BuildServiceProvider();
        _ = serviceProvider.GetRequiredService<ILookupStore>();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow { DataContext = serviceProvider.GetRequiredService<MainWindowViewModel>() };
            desktop.MainWindow = window;
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var mainWindowViewModel = (MainWindowViewModel)window.DataContext;
            mainWindowViewModel.SelectedNavMenuItem = mainWindowViewModel.NavMenuItems[0];
        }
    }
}

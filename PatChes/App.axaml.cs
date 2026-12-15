using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AtomUI;
using AtomUI.Controls;
using AtomUI.Desktop.Controls;
using AtomUI.Theme;
using AtomUI.DesignLanguages.AntDesign;
using AtomUI.Theme.Configuration;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using PatChes.Controls;
using PatChes.Controls.Arc;
using PatChes.Controls.DataGrid;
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
using AsyncNavigation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Avalonia;
using AsyncNavigation.Core;
using AtomUI.Localization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Pinnacle21.Define.Validator;
using Pinnacle21.Validator;
using Pinnacle21.Validator.Api;
using DbType = System.Data.DbType;
using VariableCodeList = PatChes.Models.Settings.VariableCodeList;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes;

public partial class App : Application
{
    private readonly SettingsService _settings;
    private readonly Func<bool> _isSystemMotionEnabled;
    private readonly SemaphoreSlim _themeLock = new(1);
    private bool _hasExplicitMotionPreference;
    private ServiceProvider? _serviceProvider;

    public App() : this(new SettingsService()) { }

    internal App(SettingsService settings, Func<bool>? isSystemMotionEnabled = null)
    {
        _settings = settings;
        _isSystemMotionEnabled = isSystemMotionEnabled ?? ThemeTransition.IsSystemMotionEnabled;
        ThemePreference = settings.GetString(UiTheme.PreferenceKey) switch
        {
            UiTheme.Light => UiTheme.Light,
            UiTheme.Dark => UiTheme.Dark,
            _ => UiTheme.System
        };

        var savedMotion = settings.GetString(UiMotion.PreferenceKey);
        if (UiMotion.TryParse(savedMotion, out var explicitLevel))
        {
            _hasExplicitMotionPreference = true;
            EffectiveMotionLevel = explicitLevel;
        }
        else
        {
            _hasExplicitMotionPreference = false;
            EffectiveMotionLevel = UiMotion.FromSystem(_isSystemMotionEnabled());
        }
        MotionPreference = UiMotion.ToPreference(EffectiveMotionLevel);
    }

    internal string ThemePreference { get; private set; }
    internal string MotionPreference { get; private set; }
    internal ArcMotionLevel EffectiveMotionLevel { get; private set; }
    internal event Action<ArcMotionLevel>? MotionLevelChanged;

    internal bool ChangeMotionPreference(string preference)
    {
        if (!UiMotion.TryParse(preference, out var level))
            return false;

        _hasExplicitMotionPreference = true;
        var changed = EffectiveMotionLevel != level || !string.Equals(MotionPreference, UiMotion.ToPreference(level), StringComparison.Ordinal);
        EffectiveMotionLevel = level;
        MotionPreference = UiMotion.ToPreference(level);
        ApplyMotionLevelToMainWindow();
        if (changed)
            MotionLevelChanged?.Invoke(level);
        return true;
    }

    internal bool RefreshSystemMotion()
    {
        if (_hasExplicitMotionPreference)
            return false;

        var level = UiMotion.FromSystem(_isSystemMotionEnabled());
        if (level == EffectiveMotionLevel)
            return false;

        EffectiveMotionLevel = level;
        MotionPreference = UiMotion.ToPreference(level);
        ApplyMotionLevelToMainWindow();
        MotionLevelChanged?.Invoke(level);
        return true;
    }

    private void ApplyMotionLevelToMainWindow()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } window })
            ArcMotion.SetLevel(window, EffectiveMotionLevel);
    }

    private void OnMainWindowActivated(object? sender, EventArgs e)
    {
        RefreshSystemMotion();
    }

    public override void Initialize()
    {
        base.Initialize();
        AvaloniaXamlLoader.Load(this);
        Hairline.Register(Resources);
        ThemeBrushes.Register(Resources);
        ActualThemeVariantChanged += (_, _) => ThemeBrushes.Apply(ActualThemeVariant == ThemeVariant.Dark);
        ThemeBrushes.Apply(ActualThemeVariant == ThemeVariant.Dark);
    }

    private bool ResolveIsDark(string? preference = null) =>
        (preference ?? ThemePreference) switch
        {
            UiTheme.Dark => true,
            UiTheme.Light => false,
            _ => PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark
        };

    internal ThemeSelection CreateThemeSelection() => ThemePreference switch
    {
        UiTheme.Dark => CreateThemeSelection(isDark: true),
        UiTheme.Light => CreateThemeSelection(isDark: false),
        _ => ThemeSelection.Of<AntDesignLanguage>().FollowSystemAppearance()
    };

    private static ThemeSelection CreateThemeSelection(bool isDark) => ThemeSelection.Of<AntDesignLanguage>()
        .WithAppearance(isDark ? ThemeAppearance.Dark : ThemeAppearance.Light);

    internal async Task<bool> ChangeThemeAsync(string preference)
    {
        await _themeLock.WaitAsync();
        try
        {
            var isDark = ResolveIsDark(preference);
            if (!await ApplyThemeWithTransitionAsync(isDark, fromUserTrigger: true))
                return false;

            ThemePreference = preference;
            return true;
        }
        finally
        {
            _themeLock.Release();
        }
    }

    private async Task RefreshSystemThemeAsync()
    {
        await _themeLock.WaitAsync();
        try
        {
            if (ThemePreference != UiTheme.System)
                return;

            await ApplyThemeWithTransitionAsync(ResolveIsDark(), fromUserTrigger: false);
        }
        finally
        {
            _themeLock.Release();
        }
    }

    private static readonly TimeSpan ThemePickerGlideDelay = TimeSpan.FromMilliseconds(320);

    private async Task<bool> ApplyThemeWithTransitionAsync(bool targetIsDark, bool fromUserTrigger)
    {
        var selection = CreateThemeSelection(targetIsDark);
        var currentIsDark = ActualThemeVariant == ThemeVariant.Dark;
        if (targetIsDark == currentIsDark ||
            ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } window })
        {
            return await ApplyThemeAsync(selection);
        }

        if (fromUserTrigger && EffectiveMotionLevel == ArcMotionLevel.Full)
        {
            // Let the theme picker's SegmentedControl pill glide to the newly selected option
            // before ThemeTransition snapshots the window and runs the UI-thread theme switch.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            await Task.Delay(ThemePickerGlideDelay);
        }

        var origin = fromUserTrigger && window is MainWindow mainWindow
            ? mainWindow.GetThemeTransitionOrigin()
            : null;
        return await ThemeTransition.RunAsync(window, origin, () => ApplyThemeAsync(selection));
    }

    private async Task<bool> ApplyThemeAsync(ThemeSelection selection)
    {
        if (this.GetThemeManager() is not { } manager)
            return false;

        try
        {
            var result = await manager.ApplyAsync(selection);
            if (result.Status is ThemeTransitionStatus.Committed or ThemeTransitionStatus.NoOp)
                return true;

            Console.Error.WriteLine(result.Exception?.ToString() ?? string.Join(Environment.NewLine, result.Diagnostics));
        }
        catch (InvalidOperationException exception)
        {
            Console.Error.WriteLine(exception);
        }

        return false;
    }

    private void OnSystemColorsChanged(object? sender, PlatformColorValues values)
    {
        Dispatcher.UIThread.Post(async () => await RefreshSystemThemeAsync());
    }

    private static void RegisterDialog<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TView,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TViewModel>(IServiceCollection services, string name)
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
        "cdisc_files.db"
    ];

    internal static string? GetDataDirectoryOverride()
    {
        var directory = Environment.GetEnvironmentVariable("PATCHES_DATA_DIRECTORY");
        return string.IsNullOrWhiteSpace(directory) ? null : Path.GetFullPath(directory);
    }

    private static string GetUserDataDirectory()
    {
        return GetDataDirectoryOverride() ?? System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "PatChes");
    }

    private static string GetDatabasePath(string databaseFileName)
    {
        return System.IO.Path.Combine(GetUserDataDirectory(), databaseFileName);
    }

    private static string GetSettingDatabasePath(string bundledPath)
    {
        var overrideDirectory = GetDataDirectoryOverride();
        if (overrideDirectory is not null)
        {
            var overridePath = Path.Combine(overrideDirectory, "cdisc_setting.db");
            if (File.Exists(overridePath))
                return overridePath;
        }

        if (File.Exists(bundledPath))
            return bundledPath;

        throw new FileNotFoundException(
            $"找不到内置的标准配置数据库：{bundledPath}", bundledPath);
    }

    internal static void AddSettingConnections(List<ConnectionConfig> connections, string settingPath, string bundledPath)
    {
        static ConnectionConfig ReadOnlySettingConnection(string id, string path) => new()
        {
            ConfigId = id,
            DbType = SqlSugar.DbType.Sqlite,
            ConnectionString = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, DefaultTimeout = 30 }.ToString(),
            IsAutoCloseConnection = true
        };

        var setting = ReadOnlySettingConnection("setting", settingPath);
        connections.Add(setting);
        if (settingPath == bundledPath)
            return;

        // Older overrides can still supply the other standards, but may predate the bundled dictionary catalog.
        var probe = new SqliteConnectionStringBuilder(setting.ConnectionString) { Pooling = false };
        using var connection = new SqliteConnection(probe.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE name = 'config_dictionary_version' AND type IN ('table', 'view')";
        if (command.ExecuteScalar() is null)
            connections.Add(ReadOnlySettingConnection(DictionaryService.BundledCatalogConnectionId, bundledPath));
    }

    private static void MigrateDatabasesToUserDirectory()
    {
        var userDataDirectory = GetUserDataDirectory();
        System.IO.Directory.CreateDirectory(userDataDirectory);
        if (GetDataDirectoryOverride() is not null)
            return;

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
            using var database = new LiteDatabase($"Filename={databasePath};Connection=direct;ReadOnly=true");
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

    private static void EnsureProjectConfigSplit(ISqlSugarClient sqlSugar)
    {
        var maintenance = sqlSugar.DbMaintenance;
        var hasLegacySdtm = maintenance.IsAnyColumn("Project", "SdtmIgVersion", false);
        var hasLegacyAdam = maintenance.IsAnyColumn("Project", "AdamIgVersion", false);
        var hasLegacyLanguage = maintenance.IsAnyColumn("Project", "Language", false);
        var hasErrorsCol = maintenance.IsAnyColumn("Project", "HasErrors", false);
        var hasValidationEngineCol = maintenance.IsAnyColumn("ProjectConfig", "ValidationEngine", false);
        var hasSdtmCtVersionCol = maintenance.IsAnyColumn("ProjectConfig", "SdtmCtVersion", false);
        var hasDataStandardVersionCol = maintenance.IsAnyColumn("ProjectConfig", "DataStandardVersion", false);

        var result = sqlSugar.Ado.UseTran(() =>
        {
            if (!hasValidationEngineCol)
                sqlSugar.Ado.ExecuteCommand($"""ALTER TABLE "ProjectConfig" ADD COLUMN "ValidationEngine" varchar(255) NULL DEFAULT '{ProjectConfig.DefaultValidationEngine}'""");
            if (!hasSdtmCtVersionCol)
                sqlSugar.Ado.ExecuteCommand($"""ALTER TABLE "ProjectConfig" ADD COLUMN "SdtmCtVersion" varchar(255) NULL DEFAULT '{ProjectConfig.DefaultSdtmCtVersion}'""");
            if (!hasDataStandardVersionCol)
                sqlSugar.Ado.ExecuteCommand($"""ALTER TABLE "ProjectConfig" ADD COLUMN "DataStandardVersion" varchar(255) NULL DEFAULT '{ProjectConfig.DefaultDataStandardVersion}'""");

            if (hasLegacySdtm || hasLegacyAdam || hasLegacyLanguage)
            {
                var sdtmExpr = hasLegacySdtm ? "COALESCE(\"SdtmIgVersion\", 2)" : "2";
                var adamExpr = hasLegacyAdam ? "COALESCE(\"AdamIgVersion\", 2)" : "2";
                var langExpr = hasLegacyLanguage ? "COALESCE(\"Language\", 0)" : "0";
                var hasErrorsExpr = hasErrorsCol ? "COALESCE(\"HasErrors\", 0)" : "0";

                sqlSugar.Ado.ExecuteCommand($"""
                    INSERT INTO "ProjectConfig" ("ProjectId", "SdtmIgVersion", "AdamIgVersion", "Language", "ValidationEngine", "SdtmCtVersion", "DataStandardVersion")
                    SELECT p."Id", {sdtmExpr}, {adamExpr}, {langExpr}, '{ProjectConfig.DefaultValidationEngine}', '{ProjectConfig.DefaultSdtmCtVersion}', '{ProjectConfig.DefaultDataStandardVersion}'
                    FROM "Project" p
                    WHERE NOT EXISTS (
                        SELECT 1 FROM "ProjectConfig" pc WHERE pc."ProjectId" = p."Id"
                    )
                    """);

                sqlSugar.Ado.ExecuteCommand("""
                    CREATE TABLE "Project_new" (
                        "Id" integer NOT NULL PRIMARY KEY AUTOINCREMENT,
                        "ProjectCode" varchar(255) NULL,
                        "ProtocolCode" varchar(255) NULL,
                        "ProtocolDescription" varchar(255) NULL,
                        "DrugCode" varchar(255) NULL,
                        "HasErrors" bit NOT NULL DEFAULT 0
                    )
                    """);

                sqlSugar.Ado.ExecuteCommand($"""
                    INSERT INTO "Project_new" ("Id", "ProjectCode", "ProtocolCode", "ProtocolDescription", "DrugCode", "HasErrors")
                    SELECT "Id", "ProjectCode", "ProtocolCode", "ProtocolDescription", "DrugCode", {hasErrorsExpr}
                    FROM "Project"
                    """);

                sqlSugar.Ado.ExecuteCommand("""DROP TABLE "Project" """);
                sqlSugar.Ado.ExecuteCommand("""ALTER TABLE "Project_new" RENAME TO "Project" """);
            }

            sqlSugar.Ado.ExecuteCommand($"""
                INSERT INTO "ProjectConfig" ("ProjectId", "SdtmIgVersion", "AdamIgVersion", "Language", "ValidationEngine", "SdtmCtVersion", "DataStandardVersion")
                SELECT p."Id", 2, 2, 0, '{ProjectConfig.DefaultValidationEngine}', '{ProjectConfig.DefaultSdtmCtVersion}', '{ProjectConfig.DefaultDataStandardVersion}'
                FROM "Project" p
                WHERE NOT EXISTS (
                    SELECT 1 FROM "ProjectConfig" pc WHERE pc."ProjectId" = p."Id"
                )
                """);

            sqlSugar.Ado.ExecuteCommand($"""
                UPDATE "ProjectConfig"
                SET "ValidationEngine" = COALESCE(NULLIF(TRIM("ValidationEngine"), ''), '{ProjectConfig.DefaultValidationEngine}'),
                    "SdtmCtVersion" = COALESCE(NULLIF(TRIM("SdtmCtVersion"), ''), '{ProjectConfig.DefaultSdtmCtVersion}'),
                    "DataStandardVersion" = COALESCE(NULLIF(TRIM("DataStandardVersion"), ''), '{ProjectConfig.DefaultDataStandardVersion}')
                WHERE "ValidationEngine" IS NULL OR TRIM("ValidationEngine") = ''
                   OR "SdtmCtVersion" IS NULL OR TRIM("SdtmCtVersion") = ''
                   OR "DataStandardVersion" IS NULL OR TRIM("DataStandardVersion") = ''
                """);

            sqlSugar.Ado.ExecuteCommand("""
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_ProjectConfig_ProjectId"
                ON "ProjectConfig" ("ProjectId")
                """);
        });

        if (!result.IsSuccess)
            throw new InvalidOperationException("Failed to migrate ProjectConfig table.", result.ErrorException);
    }

    internal const int CurrentProjectSchemaVersion = 5;

    private static void EnsureProjectIndex(ISqlSugarClient sqlSugar, string table, string index, params string[] columns)
    {
        var maintenance = sqlSugar.DbMaintenance;
        if (!maintenance.IsAnyTable(table, false) || columns.Any(column => !maintenance.IsAnyColumn(table, column, false)))
            return;

        var columnList = string.Join(", ", columns.Select(column => $"\"{column}\""));
        sqlSugar.Ado.ExecuteCommand($"CREATE INDEX IF NOT EXISTS \"{index}\" ON \"{table}\" ({columnList})");
    }

    internal static void EnsureProjectSchema(ISqlSugarClient sqlSugarProject)
    {
        var version = sqlSugarProject.Ado.GetInt("PRAGMA user_version");
        if (version >= CurrentProjectSchemaVersion)
            return;

        if (version < 1)
        {
            sqlSugarProject.Ado.ExecuteCommand("PRAGMA journal_mode=WAL");
            sqlSugarProject.CodeFirst.InitTables<Project, Document, Dataset, Variable>();
            // Keep configuration columns under explicit migrations so SQLite defaults also apply to existing rows.
            sqlSugarProject.Ado.ExecuteCommand("""
                CREATE TABLE IF NOT EXISTS ProjectConfig (
                    Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    ProjectId INTEGER NOT NULL,
                    SdtmIgVersion INTEGER NOT NULL,
                    AdamIgVersion INTEGER NOT NULL,
                    Language INTEGER NOT NULL
                )
                """);
            sqlSugarProject.CodeFirst.InitTables<CodeList, Term, Comment, Method, ValueLevel>();
            sqlSugarProject.CodeFirst.InitTables<Dictionary, Issue, DefineIssue, WhereClause>();
            EnsureProjectConfigSplit(sqlSugarProject);
            EnsureDocumentDuplicateColumns(sqlSugarProject);
        }

        var result = sqlSugarProject.Ado.UseTran(() =>
        {
            var currentVersion = sqlSugarProject.Ado.GetInt("PRAGMA user_version");
            if (currentVersion >= CurrentProjectSchemaVersion)
                return;
            if (currentVersion < 2)
                sqlSugarProject.Ado.ExecuteCommand(XptValidationStore.CreateSchemaSql);
            if (currentVersion < 3)
                sqlSugarProject.Ado.ExecuteCommand(XptValidationStore.CreateSummarySchemaSql);
            if (currentVersion < 4 && !sqlSugarProject.DbMaintenance.IsAnyColumn("ProjectConfig", nameof(ProjectConfig.ValidateStandardLabels), false))
                sqlSugarProject.Ado.ExecuteCommand("ALTER TABLE ProjectConfig ADD COLUMN ValidateStandardLabels INTEGER NOT NULL DEFAULT 1");
            if (currentVersion < 5)
            {
                EnsureProjectIndex(sqlSugarProject, "CodeList", "IX_CodeList_ProjectScope", "ProjectId", "CdiscDataType", "Id");
                EnsureProjectIndex(sqlSugarProject, "Term", "IX_Term_CodeListId", "CodeListId");
                EnsureProjectIndex(sqlSugarProject, "Term", "IX_Term_ProjectTypeCodeListUniqueId", "ProjectId", "CdiscDataType", "CodeListUniqueId", "Id");
                EnsureProjectIndex(sqlSugarProject, "WhereClause", "IX_WhereClause_ValueLevelId", "ValueLevelId");
                EnsureProjectIndex(sqlSugarProject, "Issue", "IX_Issue_ProjectTypeEntity", "ProjectId", "CdiscDataType", "EntityType", "EntityId");
                EnsureProjectIndex(sqlSugarProject, "Variable", "IX_Variable_ProjectTypeCodeList", "ProjectId", "CdiscDataType", "CodeListId");
                EnsureProjectIndex(sqlSugarProject, "ValueLevel", "IX_ValueLevel_ProjectTypeCodeList", "ProjectId", "CdiscDataType", "CodeListId");
            }
            sqlSugarProject.Ado.ExecuteCommand($"PRAGMA user_version = {CurrentProjectSchemaVersion}");
        });
        if (!result.IsSuccess)
            throw new InvalidOperationException("Failed to migrate the project schema.", result.ErrorException);
    }

    private const DynamicallyAccessedMemberTypes SqliteFactoryConstructors =
        DynamicallyAccessedMemberTypes.PublicParameterlessConstructor |
        DynamicallyAccessedMemberTypes.NonPublicConstructors;

    private const DynamicallyAccessedMemberTypes SqlSugarEntityMembers =
        DynamicallyAccessedMemberTypes.PublicParameterlessConstructor |
        DynamicallyAccessedMemberTypes.PublicProperties;

    // InstanceFactory constructs SQLite providers and builders by name.
    [DynamicDependency(SqliteFactoryConstructors, typeof(SqliteProvider))]
    [DynamicDependency(SqliteFactoryConstructors, typeof(SqliteCodeFirst))]
    [DynamicDependency(SqliteFactoryConstructors, typeof(SqliteDbFirst))]
    [DynamicDependency(SqliteFactoryConstructors, typeof(SqliteDbMaintenance))]
    [DynamicDependency(SqliteFactoryConstructors, typeof(SqliteDbBind))]
    [DynamicDependency(SqliteFactoryConstructors, typeof(SqliteBuilder))]
    [DynamicDependency(SqliteFactoryConstructors, typeof(SqliteExpressionContext))]
    [DynamicDependency(SqliteFactoryConstructors, typeof(SqliteQueryBuilder))]
    [DynamicDependency(SqliteFactoryConstructors, typeof(SqliteInsertBuilder))]
    [DynamicDependency(SqliteFactoryConstructors, typeof(SqliteUpdateBuilder))]
    [DynamicDependency(SqliteFactoryConstructors, typeof(SqliteDeleteBuilder))]
    // SQLite schema inspection materializes these types through SqlSugar's row binder.
    [DynamicDependency(SqlSugarEntityMembers, typeof(DbTableInfo))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(DbColumnInfo))]
    // Code First and row binding discover the persisted properties through reflection.
    [DynamicDependency(SqlSugarEntityMembers, typeof(Project))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(ProjectConfig))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(Document))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(Dataset))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(Variable))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(CodeList))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(Term))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(Comment))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(Method))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(ValueLevel))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(Dictionary))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(Issue))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(DefineIssue))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(WhereClause))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(DictionaryVersion))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(VariableCodeList))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(CodeListTerm))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(CodeListReference))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(SdtmCtVersion))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(SdtmCtCodeList))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(SdtmCtTerm))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(AdamCtVersion))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(AdamCtCodeList))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(AdamCtTerm))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(LoincVersion))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(LoincTerm))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(NdfRtVersion))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(NdfRtTerm))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(UniiVersion))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(UniiTerm))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(DatasetTemplate))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(VariableTemplate))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(TemplateMethod))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(TemplateDocument))]
    [DynamicDependency(SqlSugarEntityMembers, typeof(DefineXmlTerminology))]
    private static SqlSugarScope CreateDatabases(IServiceProvider _)
    {
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
            StaticConfig.EnableAot = true;

        var bundledSettingPath = Path.Combine(AppContext.BaseDirectory, "Assets", "cdisc_setting.db");
        var connections = new List<ConnectionConfig>
        {
            new() { ConfigId = "project", DbType = SqlSugar.DbType.Sqlite, ConnectionString = $"DataSource={GetDatabasePath("PatChes.db")};Default Timeout=30;Pooling=True", IsAutoCloseConnection = true, InitKeyType = InitKeyType.Attribute }
        };
        AddSettingConnections(connections, GetSettingDatabasePath(bundledSettingPath), bundledSettingPath);
        var sqlSugar = new AotSqlSugarScope(connections);
        var sqlSugarProject = sqlSugar.AsTenant().GetConnection("project");
        EnsureProjectSchema(sqlSugarProject);
        return sqlSugar;
    }

    internal static void RegisterXptValidationNavigation(IServiceCollection services) =>
        services.RegisterNavigation<XptValidationView, XptValidationViewModel>(XptValidationViewModel.NavigationKey);

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            if (PlatformSettings is { } platformSettings)
            {
                platformSettings.ColorValuesChanged += OnSystemColorsChanged;
                desktop.Exit += (_, _) => platformSettings.ColorValuesChanged -= OnSystemColorsChanged;
            }
            desktop.Exit += (_, _) => Interlocked.Exchange(ref _serviceProvider, null)?.Dispose();
        }
    }

    internal async Task<Avalonia.Controls.Window> CreateMainWindowAsync(MainWindowContext context)
    {
        var cancellationToken = context.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();

        // Keep SplashProgressBar in indeterminate mode (Fraction == null) so its
        // CompositionCustomVisual animation stays at 60fps on the render thread even while
        // the UI thread constructs MainWindow and the initial view.
        context.Progress.Report(new StartupProgress(UiText.Get(UiTextKey.SplashPreparingDatabase)));

        ServiceProvider? serviceProvider = null;
        try
        {
            var startupData = await Task.Run(async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                MigrateDatabasesToUserDirectory();

                cancellationToken.ThrowIfCancellationRequested();
                context.Progress.Report(new StartupProgress(UiText.Get(UiTextKey.SplashLoadingServices)));
                var sp = BuildAppServiceProvider();
                serviceProvider = sp;

                cancellationToken.ThrowIfCancellationRequested();
                _ = sp.GetRequiredService<SqlSugarScope>();

                var savedProjectId = await _settings.GetAsync<int?>(MainWindowViewModel.CurrentProjectIdKey)
                    .ConfigureAwait(false);
                var projectService = sp.GetRequiredService<IProjectService>();
                var (projects, projectDtos) = projectService is ProjectService concreteProjectService
                    ? await concreteProjectService.GetStartupProjectsAsync(runOnBackgroundThread: false).ConfigureAwait(false)
                    : (await projectService.GetAllProjectsAsync().ConfigureAwait(false),
                       await projectService.GetAllProjectDtosAsync().ConfigureAwait(false));

                return (ServiceProvider: sp, Projects: projects, ProjectDtos: projectDtos, SavedProjectId: savedProjectId);
            }, cancellationToken);

            Interlocked.Exchange(ref _serviceProvider, startupData.ServiceProvider)?.Dispose();
            cancellationToken.ThrowIfCancellationRequested();

            context.Progress.Report(new StartupProgress(UiText.Get(UiTextKey.SplashOpeningMainWindow)));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            var mainWindowViewModel = startupData.ServiceProvider.GetRequiredService<MainWindowViewModel>();
            mainWindowViewModel.InitializeStartupProjects(startupData.Projects, startupData.SavedProjectId);

            var window = new MainWindow { DataContext = mainWindowViewModel };
            window.AddHandler(DataGridPagesColumn.PageRequestedEvent, (_, args) =>
            {
                args.Handled = true;
                new AcrfPreviewWindow(startupData.ServiceProvider.GetRequiredService<AcrfPreviewService>(), args.PageNumber)
                    .Show(window);
            });
            ArcMotion.SetLevel(window, EffectiveMotionLevel);
            window.Activated += OnMainWindowActivated;
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.Exit += (_, _) => window.Activated -= OnMainWindowActivated;
            }

            // ContentRegion is registered synchronously inside new MainWindow().
            // Pre-navigate with preloaded rows while Splash still covers the screen so
            // MainWindow's first rendered frame is already complete.
            var initialParameters = new NavigationParameters
            {
                { ProjectViewModel.StartupProjectsParameterKey, (IReadOnlyList<ProjectDto>)startupData.ProjectDtos }
            };
            await mainWindowViewModel.InitializeNavigationAsync(
                MainWindowViewModel.DefaultNavigationKey,
                initialParameters,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            return window;
        }
        catch
        {
            if (serviceProvider is not null)
            {
                if (ReferenceEquals(Interlocked.CompareExchange(ref _serviceProvider, null, serviceProvider), serviceProvider))
                    serviceProvider.Dispose();
                else if (!ReferenceEquals(_serviceProvider, serviceProvider))
                    serviceProvider.Dispose();
            }
            throw;
        }
    }

    // LiteDB materializes both project records and the metadata used by FileStorage.OpenRead through reflection.
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor |
        DynamicallyAccessedMemberTypes.PublicProperties, typeof(ProjectFile))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor |
        DynamicallyAccessedMemberTypes.PublicProperties, typeof(LiteFileInfo<string>))]
    private ServiceProvider BuildAppServiceProvider()
    {
        var services = new ServiceCollection();
        services.AddNavigationSupport(new NavigationOptions
            {
                LoadingIndicatorDelay = TimeSpan.Zero
            })
            .RegisterInnerIndicatorProvider<DefineNavigationIndicatorProvider>()
            .AddSingleton<MainWindowViewModel>()
            .RegisterNavigation<ProjectView, ProjectViewModel>("Projects")
            .RegisterNavigation<ProjectConfigView, ProjectConfigViewModel>("ProjectConfig")
            .RegisterNavigation<SdtmDefineView, SdtmDefineViewModel>("SdtmDefine")
            .RegisterNavigation<TrialDesignView, TrialDesignViewModel>("TrialDesign")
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
        RegisterXptValidationNavigation(services);

        RegisterDialog<ProjectDialog, EditProjectViewModel>(services, "ProjectDialog");
        RegisterDialog<NewProjectDialog, NewProjectViewModel>(services, "NewProjectDialog");
        RegisterDialog<DefineValidationConfigDialog, DefineValidationConfigViewModel>(services, "DefineValidationConfigDialog");
        RegisterDialog<CustomValidationRulesDialog, CustomValidationRulesViewModel>(services, CustomValidationRulesViewModel.DialogName);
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
        RegisterDialog<ReorderKeyVariablesDialog, ReorderKeyVariablesViewModel>(services, "ReorderKeyVariables");
        RegisterDialog<CodeListDialog, CodeListDialogViewModel>(services, "CodeListDialog");
        RegisterDialog<EditTermsDialog, EditTermsViewModel>(services, "EditTermsDialog");
        RegisterDialog<UnsavedChangesDialog, UnsavedChangesViewModel>(services, "UnsavedChangesDialog");
        RegisterDialog<ConfirmDialog, ConfirmViewModel>(services, "ConfirmDialog");
        RegisterDialog<MergeCodeListsDialog, MergeCodeListsViewModel>(services, "MergeCodeListsDialog");
        RegisterDialog<BatchUpdateVariableDimensionsDialog, BatchUpdateVariableDimensionsViewModel>(services, "BatchUpdateVariableDimensionsDialog");
        RegisterDialog<BatchUpdateVariableHasNoDataDialog, BatchUpdateVariableHasNoDataViewModel>(services, "BatchUpdateVariableHasNoDataDialog");
        RegisterDialog<RestoreTrialDesignParametersDialog, RestoreTrialDesignParametersViewModel>(services, "RestoreTrialDesignParametersDialog");

        services.AddSingleton<SqlSugarScope>(CreateDatabases);
        services.AddSingleton<ISqlSugarClient>(serviceProvider => serviceProvider.GetRequiredService<SqlSugarScope>());
        var filesDatabasePath = GetDatabasePath("cdisc_files.db");
        // Use Direct mode (LiteDB's thread-safe in-process engine) instead of Shared mode:
        // SharedEngine reopens/closes the entire file + Win32 mutex on every single operation
        // (making multi-file uploads/deletes very slow) and leaks its mutex across threads in LiteDB 6 prerelease.
        services.AddSingleton<ILiteDatabase>(_ => new LiteDatabase($"Filename={filesDatabasePath};Connection=direct"));
        services.AddSingleton<AcrfPreviewService>();
        services.AddSingleton<ISdtmXptImportService, SdtmXptImportService>();
        services.AddSingleton<ISdtmDefineSpecImportService, SdtmDefineSpecImportService>();
        services.AddSingleton<TrialDesignStore>();
        services.AddSingleton<TrialDesignCatalogService>();
        services.AddSingleton(this);
        services.AddSingleton<ISettingsService>(_settings);
        services.AddSingleton<ILanguageManager>(_ => this.GetLanguageManager()
            ?? throw new InvalidOperationException("AtomUI localization has not been initialized."));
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
        services.AddSingleton<IProjectService>(serviceProvider => new ProjectService(
            new Lazy<SqlSugarScope>(serviceProvider.GetRequiredService<SqlSugarScope>),
            new Lazy<IIssueService>(serviceProvider.GetRequiredService<IIssueService>),
            new Lazy<IDatasetService>(serviceProvider.GetRequiredService<IDatasetService>),
            new Lazy<ILiteDatabase>(serviceProvider.GetRequiredService<ILiteDatabase>)));
        services.AddSingleton<IProjectConfigService, ProjectConfigService>();
        services.AddSingleton<IValueLevelService, ValueLevelService>();
        services.AddSingleton<IIssueService, IssueService>();
        services.AddSingleton<IDefineIssueService, DefineIssueService>();
        services.AddSingleton<IDictionaryService, DictionaryService>();
        services.AddSingleton<IDefineExcelExportService, DefineExcelExportService>();
        services.AddSingleton<IDefineExcelImportService, DefineExcelImportService>();
        services.AddSingleton<IDefineXmlExportService, DefineXmlExportService>();
        services.AddSingleton<IDefineValidator, DefineValidator>();
        services.AddSingleton<IDefineXmlValidationService, DefineXmlValidationService>();
        services.AddSingleton<IDataValidator, ValidatorImpl>();
        services.AddSingleton<ICustomXptRuleStore, CustomXptRuleStore>();
        services.AddSingleton<IXptValidationService, XptValidationService>();
        services.AddSingleton(sp => new XptValidationStore(sp.GetRequiredService<ISqlSugarClient>()
            .AsTenant().GetConnection("project").CurrentConnectionConfig.ConnectionString));
        services.AddSingleton<IXptValidationStore>(sp => sp.GetRequiredService<XptValidationStore>());
        services.AddSingleton<IXptValidationSummaryStore>(sp => sp.GetRequiredService<XptValidationStore>());
        services.AddSingleton<IMessageService, MessageService>();
        services.AddSingleton<INotificationService, NotificationService>();
        services.AddSingleton<IUpdateService, UpdateService>();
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

        return services.BuildServiceProvider();
    }
}

internal static class UiTheme
{
    internal const string PreferenceKey = "UiTheme";
    internal const string System = "system";
    internal const string Light = "light";
    internal const string Dark = "dark";
}

internal static class UiMotion
{
    internal const string PreferenceKey = "UiMotion";
    internal const string Full = "full";
    internal const string Reduced = "reduced";
    internal const string Off = "off";

    internal static ArcMotionLevel FromSystem(bool systemMotionEnabled) =>
        systemMotionEnabled ? ArcMotionLevel.Full : ArcMotionLevel.Off;

    internal static bool TryParse(string? preference, out ArcMotionLevel level)
    {
        switch (preference?.Trim().ToLowerInvariant())
        {
            case Full:
                level = ArcMotionLevel.Full;
                return true;
            case Reduced:
                level = ArcMotionLevel.Reduced;
                return true;
            case Off:
                level = ArcMotionLevel.Off;
                return true;
            default:
                level = ArcMotionLevel.Full;
                return false;
        }
    }

    internal static string ToPreference(ArcMotionLevel level) => level switch
    {
        ArcMotionLevel.Off => Off,
        ArcMotionLevel.Reduced => Reduced,
        _ => Full
    };
}

// The programmatically built grids and XAML share these brushes. Updating the brushes in place
// also updates existing cells, frozen headers and popups without rebuilding them or losing focus.
internal static class ThemeBrushes
{
    private static readonly Dictionary<string, (SolidColorBrush Brush, Color Light, Color Dark)> Palette = new();
    private static readonly BoxShadows ToastShadowRaisedLight = BoxShadows.Parse("0 6 18 0 #11000000, 0 1 3 0 #09000000");
    private static readonly BoxShadows ToastShadowRaisedDark = BoxShadows.Parse("0 8 22 0 #38000000");
    private static readonly BoxShadows ToastShadowFloatingLight = BoxShadows.Parse("0 20 48 0 #1B000000, 0 3 10 0 #0B000000");
    private static readonly BoxShadows ToastShadowFloatingDark = BoxShadows.Parse("0 22 55 0 #57000000");
    private static readonly BoxShadows SidebarFlyoutShadowLight = BoxShadows.Parse("0 8 24 0 #1F000000, 0 2 6 0 #0D000000");
    private static readonly BoxShadows SidebarFlyoutShadowDark = BoxShadows.Parse("0 10 28 0 #5C000000");
    private static IResourceDictionary? _resources;

    internal static readonly SolidColorBrush Workspace = Add(nameof(Workspace), "#F5F5F5", "#141414");
    internal static readonly SolidColorBrush Surface = Add(nameof(Surface), "#FFFFFF", "#1F1F1F");
    internal static readonly SolidColorBrush Subtle = Add(nameof(Subtle), "#F8F8F8", "#272727");
    internal static readonly SolidColorBrush Header = Add(nameof(Header), "#FAFAFB", "#292929");
    internal static readonly SolidColorBrush Border = Add(nameof(Border), "#D0D0D0", "#424242");
    internal static readonly SolidColorBrush Divider = Add(nameof(Divider), "#E8E8E8", "#353535");
    internal static readonly SolidColorBrush FrozenEdgeShadow = Add(nameof(FrozenEdgeShadow), "#1C000000", "#52000000");
    internal static readonly SolidColorBrush Text = Add(nameof(Text), "#181D1F", "#E5E5E5");
    internal static readonly SolidColorBrush MutedText = Add(nameof(MutedText), "#666666", "#AEAEAE");
    internal static readonly SolidColorBrush Link = Add(nameof(Link), "#1677FF", "#69B1FF");
    internal static readonly SolidColorBrush Hover = Add(nameof(Hover), "#F5FAFF", "#252F3A");
    internal static readonly SolidColorBrush Pressed = Add(nameof(Pressed), "#E8E8E8", "#404040");
    internal static readonly SolidColorBrush Selected = Add(nameof(Selected), "#D6EBFF", "#173B60");
    internal static readonly SolidColorBrush Loading = Add(nameof(Loading), "#CCFFFFFF", "#CC1F1F1F");
    internal static readonly SolidColorBrush ErrorFill = Add(nameof(ErrorFill), "#FEF2F2", "#2B1418");
    internal static readonly SolidColorBrush WarningFill = Add(nameof(WarningFill), "#FFFBEB", "#291F0F");
    internal static readonly SolidColorBrush InfoFill = Add(nameof(InfoFill), "#EFF6FF", "#132238");
    internal static readonly SolidColorBrush ErrorAccent = Add(nameof(ErrorAccent), "#EF4444", "#F87171");
    internal static readonly SolidColorBrush WarningAccent = Add(nameof(WarningAccent), "#F59E0B", "#FBBF24");
    internal static readonly SolidColorBrush InfoAccent = Add(nameof(InfoAccent), "#3B82F6", "#60A5FA");
    internal static readonly SolidColorBrush ErrorBorder = Add(nameof(ErrorBorder), "#FECACA", "#5C1D24");
    internal static readonly SolidColorBrush WarningBorder = Add(nameof(WarningBorder), "#FDE68A", "#573D12");
    internal static readonly SolidColorBrush InfoBorder = Add(nameof(InfoBorder), "#BFDBFE", "#1E3A5F");
    internal static readonly SolidColorBrush ErrorText = Add(nameof(ErrorText), "#DC2626", "#FCA5A5");
    internal static readonly SolidColorBrush WarningText = Add(nameof(WarningText), "#D97706", "#FCD34D");
    internal static readonly SolidColorBrush InfoText = Add(nameof(InfoText), "#2563EB", "#93C5FD");
    internal static readonly SolidColorBrush SearchFill = Add(nameof(SearchFill), "#FFF3CD", "#463717");
    internal static readonly SolidColorBrush CurrentSearchFill = Add(nameof(CurrentSearchFill), "#FFE082", "#654C19");
    internal static readonly SolidColorBrush DangerText = Add(nameof(DangerText), "#CD1526", "#FF817A");
    // Floating bar (solid button group): black on light pages, white on dark pages so it stays visible.
    internal static readonly SolidColorBrush SolidBarInk = Add(nameof(SolidBarInk), "#FFFFFF", "#141414");
    internal static readonly SolidColorBrush SolidBarBackground = Add(nameof(SolidBarBackground), "#0B0B0B", "#FFFFFF");
    internal static readonly SolidColorBrush SolidBarDangerInk = Add(nameof(SolidBarDangerInk), "#FF817A", "#CD1526");
    internal static readonly SolidColorBrush SolidBarHighlight = Add(nameof(SolidBarHighlight), "#2A2A2A", "#F0F0F0");
    internal static readonly SolidColorBrush SolidBarPressedHighlight = Add(nameof(SolidBarPressedHighlight), "#3D3D3D", "#E0E0E0");
    internal static readonly SolidColorBrush SolidBarDivider = Add(nameof(SolidBarDivider), "#383838", "#E4E4E4");
    internal static readonly SolidColorBrush ErrorTip = Add(nameof(ErrorTip), "#FFFFFF", "#1E1B1C");
    internal static readonly SolidColorBrush WarningTip = Add(nameof(WarningTip), "#FFFFFF", "#1F1C16");
    internal static readonly SolidColorBrush InfoTip = Add(nameof(InfoTip), "#FFFFFF", "#171E29");
    internal static readonly SolidColorBrush ToastTucked = Add(nameof(ToastTucked), "#F8F8F8", "#242424");
    internal static readonly SolidColorBrush ToastBorder = Add(nameof(ToastBorder), "#E9E9E9", "#2B2B2B");
    internal static readonly SolidColorBrush ToastBorderStrong = Add(nameof(ToastBorderStrong), "#C4C4C4", "#484848");
    internal static readonly SolidColorBrush ToastSuccess = Add(nameof(ToastSuccess), "#007824", "#4CD676");
    internal static readonly SolidColorBrush ToastWarning = Add(nameof(ToastWarning), "#AA6B00", "#FFB90F");
    internal static readonly SolidColorBrush ToastError = Add(nameof(ToastError), "#CD1526", "#FF817A");
    internal static readonly SolidColorBrush SidebarPane = Add(nameof(SidebarPane), "#FCFCFC", "#1C1C1C");
    internal static readonly SolidColorBrush SidebarRowSelected = Add(nameof(SidebarRowSelected), "#110B0B0B", "#16F2F2F2");
    internal static readonly SolidColorBrush SidebarRowHover = Add(nameof(SidebarRowHover), "#0C0B0B0B", "#0EF2F2F2");
    internal static readonly SolidColorBrush SidebarTextSecondary = Add(nameof(SidebarTextSecondary), "#585858", "#B4B4B4");
    internal static readonly SolidColorBrush SidebarTextMuted = Add(nameof(SidebarTextMuted), "#7D7D7D", "#8C8C8C");
    internal static readonly SolidColorBrush SidebarBorderSubtle = Add(nameof(SidebarBorderSubtle), "#EBEBEB", "#2E2E2E");
    internal static readonly SolidColorBrush SidebarAccent = Add(nameof(SidebarAccent), "#1677FF", "#69B1FF");
    internal static readonly SolidColorBrush TooltipBackground = Add(nameof(TooltipBackground), "#181D1F", "#F2F2F2");
    internal static readonly SolidColorBrush TooltipForeground = Add(nameof(TooltipForeground), "#FFFFFF", "#141414");
    internal static readonly SolidColorBrush TooltipBorder = Add(nameof(TooltipBorder), "#383D3F", "#D3D3D3");

    private static SolidColorBrush Add(string name, string light, string dark)
    {
        var lightColor = Color.Parse(light);
        var brush = new SolidColorBrush(lightColor);
        Palette.Add($"PatChes{name}Brush", (brush, lightColor, Color.Parse(dark)));
        return brush;
    }

    internal static void Register(IResourceDictionary resources)
    {
        _resources = resources;
        foreach (var (key, entry) in Palette)
            resources[key] = entry.Brush;
        resources["PatChesToastShadowRaised"] = ToastShadowRaisedLight;
        resources["PatChesToastShadowFloating"] = ToastShadowFloatingLight;
        resources["PatChesSidebarFlyoutShadow"] = SidebarFlyoutShadowLight;
    }

    internal static event Action? Changed;

    internal static void Apply(bool dark)
    {
        foreach (var (brush, lightColor, darkColor) in Palette.Values)
            brush.Color = dark ? darkColor : lightColor;
        if (_resources is not null)
        {
            _resources["PatChesToastShadowRaised"] = dark ? ToastShadowRaisedDark : ToastShadowRaisedLight;
            _resources["PatChesToastShadowFloating"] = dark ? ToastShadowFloatingDark : ToastShadowFloatingLight;
            _resources["PatChesSidebarFlyoutShadow"] = dark ? SidebarFlyoutShadowDark : SidebarFlyoutShadowLight;
        }
        Changed?.Invoke();
    }
}

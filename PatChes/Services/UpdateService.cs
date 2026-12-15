using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using GeneralUpdate.Core;
using GeneralUpdate.Core.Configuration;
using GeneralUpdate.Core.Download;
using GeneralUpdate.Core.Event;
using GeneralUpdate.Core.Hooks;
using PatChes.Services.Interface;
using PatChes.Services.Updates;
using PatChes.Views;

namespace PatChes.Services;

public sealed partial class UpdateService : ObservableObject, IUpdateService
{
    private readonly IMessageService _messageService;
    private readonly ISettingsService _settingsService;
    private readonly SemaphoreSlim _updateLock = new(1, 1);

    [ObservableProperty] private string? _latestVersion;
    [ObservableProperty] private bool _hasUpdateAvailable;
    [ObservableProperty] private bool _isChecking;
    [ObservableProperty] private bool _isDownloading;
    [ObservableProperty] private double _downloadProgressPercentage;
    [ObservableProperty] private string? _statusText;

    public UpdateService(IMessageService messageService, ISettingsService settingsService)
    {
        _messageService = messageService;
        _settingsService = settingsService;
        CurrentVersion = PatChesUpgradeRunner.GetCurrentAppVersion();
    }

    public string CurrentVersion { get; }

    /// <summary>
    /// Whether a GitHub token is configured (environment variable or settings.json),
    /// which raises the Releases API rate limit from 60 to 5000 requests per hour.
    /// </summary>
    public bool HasGitHubToken => !string.IsNullOrWhiteSpace(GitHubReleaseDownloadSource.ResolveToken());

    public async Task SetGitHubTokenAsync(string? token)
    {
        var normalized = string.IsNullOrWhiteSpace(token) ? null : token.Trim();

        await _settingsService.SetAsync(GitHubReleaseDownloadSource.TokenSettingsKey, normalized).ConfigureAwait(false);
        await _settingsService.SaveAsync().ConfigureAwait(false);
        OnPropertyChanged(nameof(HasGitHubToken));
    }

    public async Task CheckForUpdatesAsync(bool isManualCheck)
    {
        if (!await _updateLock.WaitAsync(0).ConfigureAwait(false))
        {
            if (isManualCheck)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                    _messageService.Info(UiText.Get(UiTextKey.CheckingForUpdates)));
            }

            return;
        }

        var updateDetected = false;
        var userConfirmedUpdate = false;
        Exception? capturedError = null;
        ILoadingMessageHandle? checkingToast = null;

        void CompleteInfo(string message)
        {
            if (checkingToast is not null)
            {
                checkingToast.Info(message);
                checkingToast = null;
            }
            else
            {
                _messageService.Info(message);
            }
        }

        void CompleteSuccess(string message)
        {
            if (checkingToast is not null)
            {
                checkingToast.Success(message);
                checkingToast = null;
            }
            else
            {
                _messageService.Success(message);
            }
        }

        void CompleteError(string message)
        {
            if (checkingToast is not null)
            {
                checkingToast.Error(message);
                checkingToast = null;
            }
            else
            {
                _messageService.Error(message);
            }
        }

        void DismissCheckingToast()
        {
            checkingToast?.Close();
            checkingToast = null;
        }

        try
        {
            if (isManualCheck)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    IsChecking = true;
                    IsDownloading = false;
                    LatestVersion = null;
                    HasUpdateAvailable = false;
                    DownloadProgressPercentage = 0;
                    StatusText = UiText.Get(UiTextKey.CheckingForUpdates);
                    checkingToast = _messageService.Loading(UiText.Get(UiTextKey.CheckingForUpdates));
                });
            }

            GitHubReleaseDownloadSource.LastFetchedRelease = null;
            var downloadSource = new GitHubReleaseDownloadSource();
            var downloadResult = await downloadSource.ListAsync().ConfigureAwait(false);
            if (!downloadResult.HasMainUpdate || downloadResult.Assets.Count == 0)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    IsChecking = false;
                    IsDownloading = false;
                    StatusText = null;
                    if (isManualCheck)
                        CompleteInfo(UiText.Get(UiTextKey.NoReleasePackageFound));
                });
                return;
            }

            if (!DownloadPlanBuilder.HasUpdate(downloadResult.Assets, AppType.Client, CurrentVersion))
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    IsChecking = false;
                    StatusText = null;
                    if (isManualCheck)
                        CompleteSuccess(string.Format(UiText.Get(UiTextKey.AlreadyLatestVersion), CurrentVersion));
                });
                return;
            }

            GitHubReleaseDownloadSource.UseResultForNextList(downloadResult);

            PatChesClientUpdateHooks.BeforeUpdateConfirmationAsync = async context =>
            {
                // A missing target means GeneralUpdate has no package to apply.
                var targetVersion = context.TargetVersion;
                if (string.IsNullOrWhiteSpace(targetVersion))
                    return false;

                var releaseNotes = FormatReleaseNotesSummary(GitHubReleaseDownloadSource.LastFetchedRelease?.ReleaseNotes);

                var confirmed = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    IsChecking = false;
                    DismissCheckingToast();
                    var prompt = string.IsNullOrWhiteSpace(releaseNotes)
                        ? string.Format(UiText.Get(UiTextKey.UpdateAvailablePrompt), targetVersion, CurrentVersion)
                        : string.Format(UiText.Get(UiTextKey.UpdateAvailablePromptWithNotes), targetVersion, CurrentVersion, releaseNotes);

                    var accepted = await UiDialog.ConfirmAsync(prompt, UiText.Get(UiTextKey.UpdateAvailableTitle));
                    if (!accepted)
                        return false;

                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime
                        {
                            MainWindow: MainWindow mainWindow
                        } && !mainWindow.TryPrepareForUpdateExit())
                    {
                        return false;
                    }

                    IsDownloading = true;
                    DownloadProgressPercentage = 0;
                    StatusText = string.Format(UiText.Get(UiTextKey.DownloadingUpdate), targetVersion, 0);
                    return true;
                });

                userConfirmedUpdate = confirmed;
                return confirmed;
            };

            PatChesClientUpdateHooks.BeforeLaunchUpdater = () =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime
                        {
                            MainWindow: MainWindow mainWindow
                        })
                    {
                        mainWindow.AllowCloseForUpdate();
                    }
                });
            };

            EventManager.Instance.Clear();

            var request = BuildUpdateRequest();

            var bootstrap = new GeneralUpdateBootstrap()
                .SetConfig(request)
                .SetOption(Option.AppType, AppType.Client)
                .SetOption(Option.PatchEnabled, false)
                .SetOption(Option.BackupEnabled, true)
                .SetOption(Option.VerifyChecksum, true)
                .SetOption(Option.DownloadTimeout, 120)
                .SetOption(Option.RetryCount, 3)
                .DownloadSource<GitHubReleaseDownloadSource>()
                .Strategy<PatChesUpdateOsStrategy>()
                .UpdateReporter<NoOpUpdateReporter>()
                .Hooks<PatChesClientUpdateHooks>()
                .AddListenerUpdateInfo((_, args) => OnUpdateInfo(args, ref updateDetected))
                .AddListenerMultiDownloadStatistics((_, args) => OnDownloadStatistics(args))
                .AddListenerMultiAllDownloadCompleted((_, args) => OnAllDownloadCompleted(args))
                .AddListenerMultiDownloadError((_, args) =>
                {
                    capturedError ??= args.Exception ?? new InvalidOperationException("Download failed.");
                })
                .AddListenerException((_, args) =>
                {
                    capturedError ??= args.Exception ?? new InvalidOperationException(args.Message);
                });

            await Task.Run(() => bootstrap.LaunchAsync()).ConfigureAwait(false);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                IsChecking = false;
                IsDownloading = false;

                if (capturedError is not null)
                {
                    StatusText = null;
                    if (isManualCheck || userConfirmedUpdate)
                    {
                        CompleteError(string.Format(UiText.Get(UiTextKey.UpdateCheckFailed), capturedError.Message));
                    }
                    else
                    {
                        DismissCheckingToast();
                    }
                    return;
                }

                if (!updateDetected)
                {
                    StatusText = null;
                    if (isManualCheck)
                    {
                        if (GitHubReleaseDownloadSource.LastFetchedRelease is null)
                        {
                            CompleteInfo(UiText.Get(UiTextKey.NoReleasePackageFound));
                        }
                        else
                        {
                            CompleteSuccess(string.Format(UiText.Get(UiTextKey.AlreadyLatestVersion), CurrentVersion));
                        }
                    }
                }
                else if (!userConfirmedUpdate)
                {
                    StatusText = null;
                    DismissCheckingToast();
                }
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                IsChecking = false;
                IsDownloading = false;
                StatusText = null;
                if (isManualCheck || userConfirmedUpdate)
                {
                    CompleteError(string.Format(UiText.Get(UiTextKey.UpdateCheckFailed), ex.Message));
                }
                else
                {
                    DismissCheckingToast();
                }
            });
        }
        finally
        {
            DismissCheckingToast();
            GitHubReleaseDownloadSource.ClearNextListResult();
            PatChesClientUpdateHooks.BeforeUpdateConfirmationAsync = null;
            PatChesClientUpdateHooks.BeforeLaunchUpdater = null;
            _updateLock.Release();
        }
    }

    private UpdateRequest BuildUpdateRequest()
    {
        var installPath = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var updaterDir = PatChesUpgradeRunner.GetUpdaterStagingDirectory();

        // Keep local generalupdate.manifest.json synchronized with the assembly's actual version
        // so AppMetadataDiscoverer always sees the real running version.
        SyncLocalManifestVersion(installPath, CurrentVersion);

        return new UpdateRequest
        {
            MainAppName = PatChesUpgradeRunner.GetMainExecutableName(),
            UpdateAppName = PatChesUpgradeRunner.GetUpgradeExecutableName(),
            InstallPath = installPath,
            UpdatePath = updaterDir,
            ClientVersion = CurrentVersion,
            UpgradeClientVersion = CurrentVersion,
            UpdateUrl = GitHubReleaseDownloadSource.LatestReleaseApiUrl,
            UpdateLogUrl = $"{GitHubReleaseDownloadSource.RepositoryUrl}/releases",
            AppSecretKey = "PatChes-GitHub-Releases",
            Directories = ["configs", ".backups", "logs"],
            Files = ["PatChes.db", "cdisc_files.db", "setting.db"]
        };
    }

    private static void SyncLocalManifestVersion(string installPath, string currentVersion)
    {
        try
        {
            var manifestPath = Path.Combine(installPath, ManifestInfo.FileName);
            if (File.Exists(manifestPath))
            {
                ManifestInfo.TryUpdateVersion(installPath, clientVersion: currentVersion, upgradeClientVersion: currentVersion);
            }
        }
        catch
        {
            // Ignore manifest write issues in read-only directories.
        }
    }

    private void OnUpdateInfo(UpdateInfoEventArgs args, ref bool updateDetected)
    {
        var entries = args.Info?.Body;
        var latestEntry = entries?.LastOrDefault();
        if (args.Info?.Code == 200 && latestEntry is not null && !string.IsNullOrWhiteSpace(latestEntry.Version))
        {
            updateDetected = true;
            var version = latestEntry.Version;
            Dispatcher.UIThread.Post(() =>
            {
                LatestVersion = version;
                HasUpdateAvailable = true;
            });
        }
    }

    private void OnDownloadStatistics(MultiDownloadStatisticsEventArgs args)
    {
        var percentage = Math.Clamp(args.ProgressPercentage, 0, 100);
        var targetVersion = LatestVersion ?? GitHubReleaseDownloadSource.LastFetchedRelease?.Version ?? string.Empty;

        Dispatcher.UIThread.Post(() =>
        {
            IsDownloading = true;
            DownloadProgressPercentage = percentage;
            StatusText = string.Format(UiText.Get(UiTextKey.DownloadingUpdate), targetVersion, percentage);
        });
    }

    private void OnAllDownloadCompleted(MultiAllDownloadCompletedEventArgs args)
    {
        if (!args.IsAllDownloadCompleted)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            DownloadProgressPercentage = 100;
            StatusText = UiText.Get(UiTextKey.UpdateDownloadCompleted);
            _messageService.Success(UiText.Get(UiTextKey.UpdateDownloadCompleted));
        });
    }

    private static string FormatReleaseNotesSummary(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
            return string.Empty;

        var cleaned = notes.Trim();
        const int maxLength = 360;
        return cleaned.Length <= maxLength
            ? cleaned
            : $"{cleaned[..maxLength].TrimEnd()}…";
    }
}

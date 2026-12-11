using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GeneralUpdate.Core.Configuration;
using GeneralUpdate.Core.Download;
using PatChes.Services.Updates;
using Xunit;

namespace PatChes.Xpt.Tests;

public sealed class GitHubReleaseUpdateTests
{
    [Fact]
    public async Task GitHubReleaseDownloadSource_ParsesLatestReleaseAndBuildsDownloadPlan()
    {
        const string sha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
        const string releaseJson = $$"""
        {
          "id": 123456,
          "tag_name": "v0.0.2",
          "name": "PatChes v0.0.2",
          "draft": false,
          "prerelease": false,
          "published_at": "2026-11-23T12:00:00Z",
          "html_url": "https://github.com/fzxbl237/PatChes/releases/tag/v0.0.2",
          "body": "- Added GeneralUpdate auto-update via GitHub Releases",
          "assets": [
            {
              "name": "PatChes-win-x64-0.0.2.zip",
              "browser_download_url": "https://github.com/fzxbl237/PatChes/releases/download/v0.0.2/PatChes-win-x64-0.0.2.zip",
              "size": 52428800,
              "digest": "sha256:{{sha256}}"
            }
          ]
        }
        """;

        using var httpClient = new HttpClient(new StubHttpMessageHandler(releaseJson));
        var source = new GitHubReleaseDownloadSource(httpClient, GitHubReleaseDownloadSource.LatestReleaseApiUrl);

        var result = await source.ListAsync();

        Assert.True(result.HasMainUpdate);
        var asset = Assert.Single(result.Assets);
        Assert.Equal("PatChes-win-x64-0.0.2", asset.Name);
        Assert.Equal("0.0.2", asset.Version);
        Assert.Equal("https://github.com/fzxbl237/PatChes/releases/download/v0.0.2/PatChes-win-x64-0.0.2.zip", asset.Url);
        Assert.Equal(sha256, asset.SHA256);
        Assert.Equal((int)AppType.Client, asset.AppType);
        Assert.True(DownloadPlanBuilder.HasUpdate(result.Assets, AppType.Client, "0.0.1"));
        Assert.Equal(asset, Assert.Single(DownloadPlanBuilder.Build(result.Assets, "0.0.1").Assets));
        Assert.False(DownloadPlanBuilder.HasUpdate(result.Assets, AppType.Client, "0.0.2"));
        Assert.Empty(DownloadPlanBuilder.Build(result.Assets, "0.0.2").Assets);
        Assert.Empty(DownloadPlanBuilder.Build(result.Assets, "0.0.3").Assets);
    }

    [Fact]
    public async Task GitHubReleaseDownloadSource_WithoutZipAssetDoesNotPlanAnUpdate()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler("""
            {
                "tag_name": "v0.0.2",
                "assets": [{
                    "name": "versions.json",
                    "browser_download_url": "https://github.com/fzxbl237/PatChes/releases/download/v0.0.2/versions.json"
                }]
            }
            """));
        var source = new GitHubReleaseDownloadSource(httpClient);

        var result = await source.ListAsync();

        Assert.False(result.HasMainUpdate);
        Assert.Empty(result.Assets);
        Assert.Empty(DownloadPlanBuilder.Build(result.Assets, "0.0.1").Assets);
    }

    [Fact]
    public async Task GitHubReleaseDownloadSource_ParsesSevenZipAssetAndPrefersSevenZipForSamePlatform()
    {
        const string sha256SevenZip = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string sha256Zip = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        const string sevenZipOnlyJson = $$"""
        {
          "id": 234567,
          "tag_name": "v0.0.5",
          "name": "PatChes v0.0.5",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "PatChes-win-x64-0.0.5.7z",
              "browser_download_url": "https://github.com/fzxbl237/PatChes/releases/download/v0.0.5/PatChes-win-x64-0.0.5.7z",
              "size": 12345678,
              "digest": "sha256:{{sha256SevenZip}}"
            }
          ]
        }
        """;

        using (var httpClient = new HttpClient(new StubHttpMessageHandler(sevenZipOnlyJson)))
        {
            var source = new GitHubReleaseDownloadSource(httpClient, GitHubReleaseDownloadSource.LatestReleaseApiUrl);
            var result = await source.ListAsync();

            Assert.True(result.HasMainUpdate);
            var asset = Assert.Single(result.Assets);
            Assert.Equal("PatChes-win-x64-0.0.5", asset.Name);
            Assert.Equal("0.0.5", asset.Version);
            Assert.EndsWith(".7z", asset.Url);
            Assert.Equal(sha256SevenZip, asset.SHA256);
            Assert.True(DownloadPlanBuilder.HasUpdate(result.Assets, AppType.Client, "0.0.4"));
        }

        const string bothAssetsJson = $$"""
        {
          "id": 234568,
          "tag_name": "v0.0.6",
          "name": "PatChes v0.0.6",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "PatChes-win-x64-0.0.6.zip",
              "browser_download_url": "https://github.com/fzxbl237/PatChes/releases/download/v0.0.6/PatChes-win-x64-0.0.6.zip",
              "size": 52428800,
              "digest": "sha256:{{sha256Zip}}"
            },
            {
              "name": "PatChes-win-x64-0.0.6.7z",
              "browser_download_url": "https://github.com/fzxbl237/PatChes/releases/download/v0.0.6/PatChes-win-x64-0.0.6.7z",
              "size": 18000000,
              "digest": "sha256:{{sha256SevenZip}}"
            }
          ]
        }
        """;

        using (var httpClient = new HttpClient(new StubHttpMessageHandler(bothAssetsJson)))
        {
            var source = new GitHubReleaseDownloadSource(httpClient, GitHubReleaseDownloadSource.LatestReleaseApiUrl);
            var result = await source.ListAsync();

            Assert.True(result.HasMainUpdate);
            var asset = Assert.Single(result.Assets);
            Assert.Equal("PatChes-win-x64-0.0.6", asset.Name);
            Assert.EndsWith(".7z", asset.Url);
            Assert.Equal(sha256SevenZip, asset.SHA256);
        }
    }

    [Theory]
    [InlineData(
        "N3q8ryccAAN0QT+6xAAAAAAAAAAiAAAAAAAAAC9PB4UAMRpKHrZttYyg6Yn6aEetzdN1fuqPkZ//4fvAAAAAgTMHrg/P2W+8D+vqngENYgON00xCPw55V1VHvIc6ZMspHK2CIYcBDzUh62vG7wOa0HSiTsbQlMRyw7q4aYgrQd4pyHksZIXq4DQBDgpRKIh7ZB9dlqPMRsYhMffHfRc2ENGgLgpTrjCi+Kw6qDeRJWzhoYXGPG48XRd5Upuoe63xymelrhHkUDyAJjz76SUxyaSELrN+04liUPN5zWvqp//SjZAAFwYdAQmApwAHCwEAASMDAQEFXQAAgAAMgYAKAXQ7u/8AAA==",
        "binary-7z",
        "<rule7z/>")]
    [InlineData(
        "N3q8ryccAAO7mRY9qwAAAAAAAAAiAAAAAAAAAGCjkjAAMxsISGpsCa8yHerhIyqp4///O3wAAAAAgTMHrg/Pbu6MB8hDgIOBW/+sds94Pw5xriiEkQIiBIMbYUMjJ8js0meB30PmO/GnZchGedKyQLAuoJ5N2KRNSUdlIqg/zzKDa2pu+RvaAU3zrW5ZveyrSVlXtj/zIgA+1rsCJq0E5QBc+ag0x9oOtQTTuKdp+dm7hKXlFn8fGTthL61a5up3wujXN8dQ//jp+QAXBhcBCYCUAAcLAQABIwMBAQVdAACAAAyA4woBCGPCHwAA",
        "flat-7z",
        "<flat/>")]
    public async Task PatChesUpdateOsStrategy_ExtractsWrappedAndFlatSevenZipArchives(
        string archiveBase64, string expectedExeContent, string expectedConfigContent)
    {
        const string packageName = "PatChes-win-x64-0.0.5";
        var testDir = Directory.CreateTempSubdirectory("patches-update-7z-test-");
        try
        {
            var downloadDir = testDir.CreateSubdirectory("downloads");
            var installDir = testDir.CreateSubdirectory("install");
            // GeneralUpdate stages downloaded packages using Format.Zip (".zip" suffix) regardless of URL extension;
            // PatChesUpdateOsStrategy detects .7z by magic bytes after SHA-256 verification.
            var stagedArchivePath = Path.Combine(downloadDir.FullName, $"{packageName}.zip");
            var archiveBytes = Convert.FromBase64String(archiveBase64);
            await File.WriteAllBytesAsync(stagedArchivePath, archiveBytes);

            Assert.True(PatChesUpdateOsStrategy.IsSevenZipArchive(stagedArchivePath));

            var strategy = new PatChesUpdateOsStrategy { Reporter = new NoOpUpdateReporter() };
            strategy.Create(new UpdateContext
            {
                InstallPath = installDir.FullName,
                TempPath = downloadDir.FullName,
                Format = Format.Zip,
                Encoding = Encoding.UTF8,
                PatchEnabled = false,
                UpdateVersions = [new VersionEntry
                {
                    Name = packageName,
                    Version = "0.0.5",
                    Hash = Convert.ToHexString(SHA256.HashData(archiveBytes)),
                    AppType = (int)AppType.Client,
                    PackageType = (int)PackageType.Unspecified
                }]
            });

            await strategy.ExecuteAsync();

            Assert.True(strategy.AllPackagesSucceeded);
            Assert.Equal(expectedExeContent, File.ReadAllText(Path.Combine(installDir.FullName, "PatChes.exe")));
            Assert.Equal(expectedConfigContent, File.ReadAllText(Path.Combine(installDir.FullName, "configs", "rule.xml")));
        }
        finally
        {
            testDir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PatChesUpdateOsStrategy_ExtractsWrappedZipWithoutPatching()
    {
        const string packageName = "PatChes-win-x64-0.0.2";
        var testDir = Directory.CreateTempSubdirectory("patches-update-test-");
        try
        {
            var downloadDir = testDir.CreateSubdirectory("downloads");
            var installDir = testDir.CreateSubdirectory("install");
            var tempZip = Path.Combine(downloadDir.FullName, $"{packageName}.zip");
            using (var archive = ZipFile.Open(tempZip, ZipArchiveMode.Create))
            {
                var exeEntry = archive.CreateEntry("PatChes-win-x64/PatChes.exe");
                using (var writer = new StreamWriter(exeEntry.Open(), Encoding.UTF8))
                    writer.Write("binary");

                var cfgEntry = archive.CreateEntry("PatChes-win-x64/configs/rule.xml");
                using (var writer = new StreamWriter(cfgEntry.Open(), Encoding.UTF8))
                    writer.Write("<rule/>");
            }

            var strategy = new PatChesUpdateOsStrategy { Reporter = new NoOpUpdateReporter() };
            strategy.Create(new UpdateContext
            {
                InstallPath = installDir.FullName,
                TempPath = downloadDir.FullName,
                Format = Format.Zip,
                Encoding = Encoding.UTF8,
                PatchEnabled = false,
                UpdateVersions = [new VersionEntry
                {
                    Name = packageName,
                    Version = "0.0.2",
                    Hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(tempZip))),
                    AppType = (int)AppType.Client,
                    PackageType = (int)PackageType.Unspecified
                }]
            });

            await strategy.ExecuteAsync();

            Assert.True(strategy.AllPackagesSucceeded);
            Assert.Equal("binary", File.ReadAllText(Path.Combine(installDir.FullName, "PatChes.exe")));
            Assert.Equal("<rule/>", File.ReadAllText(Path.Combine(installDir.FullName, "configs", "rule.xml")));
        }
        finally
        {
            testDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void PatChesUpgradeRunner_UsesVersionZeroZeroOne()
    {
        Assert.Equal("0.0.1", PatChesUpgradeRunner.GetCurrentAppVersion());
    }

    [Fact]
    public void PatChesUpgradeRunner_DetectsUpgradeArgument()
    {
        Assert.True(PatChesUpgradeRunner.IsUpgradeProcess([PatChesUpgradeRunner.UpgradeArgument]));
        Assert.False(PatChesUpgradeRunner.IsUpgradeProcess([]));
    }

    private sealed class StubHttpMessageHandler(string responseBody) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
            };
            return Task.FromResult(response);
        }
    }
}

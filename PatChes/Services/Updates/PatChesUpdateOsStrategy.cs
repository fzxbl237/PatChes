using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using GeneralUpdate.Core.Configuration;
using GeneralUpdate.Core.Download.Reporting;
using GeneralUpdate.Core.Pipeline;
using GeneralUpdate.Core.Strategy;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace PatChes.Services.Updates;

/// <summary>
/// Custom GeneralUpdate OS strategy for GitHub Releases full-package updates supporting both
/// <c>.zip</c> and <c>.7z</c> archives.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item><description>Runs <see cref="HashMiddleware"/> only when a non-empty SHA-256 digest is available for the release asset.</description></item>
///   <item><description>Detects <c>.7z</c> vs <c>.zip</c> by archive magic bytes so GeneralUpdate's <c>.zip</c> staging filename works transparently for <c>.7z</c> assets.</description></item>
///   <item><description>Strips single wrapper root directories (e.g. <c>PatChes-win-x64/...</c>) for both <c>.zip</c> and <c>.7z</c> packages so files extract directly into <c>InstallPath</c>.</description></item>
/// </list>
/// </remarks>
public sealed class PatChesUpdateOsStrategy : WindowsStrategy
{
    private static readonly byte[] SevenZipMagic = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];

    protected override PipelineBuilder BuildPipeline(PipelineContext context)
    {
        var hash = context.Get<string>("Hash");
        var hasHash = !string.IsNullOrWhiteSpace(hash);
        var patchEnabled = context.Get<bool?>("PatchEnabled") ?? true;
        var packageType = context.Get<int>("PackageType");
        var needsPatch = patchEnabled && packageType != (int)PackageType.Full;
        var archivePath = context.Get<string>("ZipFilePath");
        var isSevenZip = IsSevenZipArchive(archivePath);

        return new PipelineBuilder(context)
            .UseMiddlewareIf<HashMiddleware>(hasHash)
            .UseMiddlewareIf<NormalizeZipRootMiddleware>(!isSevenZip)
            .UseMiddlewareIf<CompressMiddleware>(!isSevenZip)
            .UseMiddlewareIf<ExtractSevenZipMiddleware>(isSevenZip)
            .UseMiddlewareIf<PatchMiddleware>(needsPatch);
    }

    internal static bool IsSevenZipArchive(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return false;

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length < SevenZipMagic.Length)
                return false;

            Span<byte> header = stackalloc byte[6];
            var read = stream.Read(header);
            return read == SevenZipMagic.Length && header.SequenceEqual(SevenZipMagic);
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Extracts a <c>.7z</c> update archive directly into the target directory in a single sequential
/// streaming pass (optimal for solid 7z archives), automatically stripping a single wrapper root folder.
/// </summary>
public sealed class ExtractSevenZipMiddleware : IMiddleware
{
    public Task InvokeAsync(PipelineContext context)
    {
        var archivePath = context.Get<string>("ZipFilePath");
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
            return Task.CompletedTask;

        var patchEnabled = context.Get<bool?>("PatchEnabled") ?? true;
        var packageType = context.Get<int>("PackageType");
        var needsPatch = patchEnabled && packageType != (int)PackageType.Full;
        var destinationDir = needsPatch
            ? context.Get<string>("PatchPath")
            : context.Get<string>("SourcePath");
        if (string.IsNullOrWhiteSpace(destinationDir))
            destinationDir = context.Get<string>("SourcePath");
        if (string.IsNullOrWhiteSpace(destinationDir))
            throw new InvalidOperationException("Target extraction directory was not provided in the update pipeline context.");

        return Task.Run(() => ExtractArchive(archivePath, destinationDir));
    }

    internal static void ExtractArchive(string archivePath, string destinationDirectory)
    {
        var destRoot = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(destRoot);
        var destRootWithSeparator = destRoot.EndsWith(Path.DirectorySeparatorChar)
            ? destRoot
            : destRoot + Path.DirectorySeparatorChar;

        using var archive = SevenZipArchive.Open(archivePath);
        var fileKeys = archive.Entries
            .Where(entry => !entry.IsDirectory && !string.IsNullOrWhiteSpace(entry.Key))
            .Select(entry => entry.Key!)
            .ToList();

        if (fileKeys.Count == 0)
            return;

        var commonRootPrefix = NormalizeZipRootMiddleware.DetectCommonRootPrefix(fileKeys);

        using var reader = archive.ExtractAllEntries();
        var options = new ExtractionOptions
        {
            Overwrite = true,
            PreserveFileTime = true
        };

        while (reader.MoveToNextEntry())
        {
            var entry = reader.Entry;
            if (entry.IsDirectory || string.IsNullOrWhiteSpace(entry.Key))
                continue;

            var normalizedName = entry.Key.Replace('\\', '/').TrimStart('/');
            if (!string.IsNullOrEmpty(commonRootPrefix))
            {
                if (!normalizedName.StartsWith(commonRootPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                normalizedName = normalizedName[commonRootPrefix.Length..];
            }

            if (string.IsNullOrEmpty(normalizedName) || normalizedName.EndsWith('/'))
                continue;

            var relativePath = normalizedName.Replace('/', Path.DirectorySeparatorChar);
            var targetPath = Path.GetFullPath(Path.Combine(destRoot, relativePath));
            if (!targetPath.StartsWith(destRootWithSeparator, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Archive entry '{entry.Key}' escapes the target directory.");

            var parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            reader.WriteEntryToFile(targetPath, options);
        }
    }
}

/// <summary>
/// Ensures that if a GitHub Release ZIP archive wraps all files inside a single top-level directory
/// without an explicit directory entry at index 0, the archive is normalized before extraction
/// so that <see cref="CompressMiddleware"/> extracts files directly into <c>InstallPath</c>.
/// </summary>
public sealed class NormalizeZipRootMiddleware : IMiddleware
{
    private static readonly string[] KnownAppSubdirectories =
    [
        "configs",
        "runtimes",
        "Assets",
        "ref"
    ];

    public Task InvokeAsync(PipelineContext context)
    {
        var zipFilePath = context.Get<string>("ZipFilePath");
        if (string.IsNullOrWhiteSpace(zipFilePath) || !File.Exists(zipFilePath))
            return Task.CompletedTask;

        return Task.Run(() => NormalizeArchiveIfNeeded(zipFilePath));
    }

    internal static string? DetectCommonRootPrefix(IEnumerable<string> entryPaths)
    {
        string? commonRootPrefix = null;
        var hasEntries = false;

        foreach (var rawPath in entryPaths)
        {
            hasEntries = true;
            var normalized = rawPath.Replace('\\', '/').TrimStart('/');
            var slashIndex = normalized.IndexOf('/');
            if (slashIndex <= 0)
            {
                // At least one file is already at the root of the archive.
                return null;
            }

            var topSegment = normalized[..slashIndex];
            if (KnownAppSubdirectories.Contains(topSegment, StringComparer.OrdinalIgnoreCase))
            {
                return null;
            }

            if (commonRootPrefix is null)
            {
                commonRootPrefix = topSegment + "/";
            }
            else if (!string.Equals(commonRootPrefix, topSegment + "/", StringComparison.OrdinalIgnoreCase))
            {
                // Multiple distinct top-level directories exist at root.
                return null;
            }
        }

        return hasEntries ? commonRootPrefix : null;
    }

    internal static void NormalizeArchiveIfNeeded(string zipFilePath)
    {
        string? commonRootPrefix;

        using (var stream = new FileStream(zipFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
        {
            var fileEntries = archive.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name))
                .Select(e => e.FullName)
                .ToList();

            if (fileEntries.Count == 0)
                return;

            commonRootPrefix = DetectCommonRootPrefix(fileEntries);
        }

        if (string.IsNullOrEmpty(commonRootPrefix))
            return;

        var tempZipPath = zipFilePath + ".normalized.tmp";
        try
        {
            using (var sourceStream = new FileStream(zipFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sourceArchive = new ZipArchive(sourceStream, ZipArchiveMode.Read))
            using (var targetStream = new FileStream(tempZipPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var targetArchive = new ZipArchive(targetStream, ZipArchiveMode.Create))
            {
                foreach (var entry in sourceArchive.Entries)
                {
                    var normalizedName = entry.FullName.Replace('\\', '/').TrimStart('/');
                    if (!normalizedName.StartsWith(commonRootPrefix, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var strippedName = normalizedName[commonRootPrefix.Length..];
                    if (string.IsNullOrEmpty(strippedName) || strippedName.EndsWith('/'))
                        continue;

                    var newEntry = targetArchive.CreateEntry(strippedName, CompressionLevel.Optimal);
                    newEntry.LastWriteTime = entry.LastWriteTime;
                    using var entrySource = entry.Open();
                    using var entryTarget = newEntry.Open();
                    entrySource.CopyTo(entryTarget);
                }
            }

            File.Copy(tempZipPath, zipFilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempZipPath))
            {
                try { File.Delete(tempZipPath); } catch { /* ignore cleanup errors */ }
            }
        }
    }
}

/// <summary>
/// No-op status reporter for serverless GitHub Releases updates.
/// </summary>
public sealed class NoOpUpdateReporter : IUpdateReporter
{
    public Task ReportAsync(UpdateReport report, System.Threading.CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

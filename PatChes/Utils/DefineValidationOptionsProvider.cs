using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using PatChes.Models;
using PatChes.Services;

namespace PatChes.Utils;

public sealed record DefineValidationOptions(
    IReadOnlyList<string> Engines,
    IReadOnlyDictionary<string, IReadOnlyList<string>> DataStandardsByEngine,
    IReadOnlyList<string> SdtmCtVersions)
{
    public IReadOnlyList<string> GetDataStandardsForEngine(string? engine)
    {
        if (!string.IsNullOrWhiteSpace(engine) &&
            DataStandardsByEngine.TryGetValue(engine, out var list) &&
            list.Count > 0)
        {
            return list;
        }

        if (DataStandardsByEngine.TryGetValue(ProjectConfig.DefaultValidationEngine, out var defaultList) &&
            defaultList.Count > 0)
        {
            return defaultList;
        }

        return [ProjectConfig.DefaultDataStandardVersion];
    }

    public static string? FindMatchingDataStandard(IReadOnlyList<string> options, string? previous)
    {
        if (string.IsNullOrWhiteSpace(previous))
            return null;

        var prefixIndex = previous.IndexOf('(');
        var prefix = (prefixIndex > 0 ? previous[..prefixIndex] : previous).Trim();
        if (string.IsNullOrWhiteSpace(prefix))
            return null;

        return options.FirstOrDefault(option =>
            option.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }
}

public static class DefineValidationOptionsProvider
{
    public static DefineValidationOptions Load()
    {
        var engines = new List<string>();
        var dataStandardsByEngine = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var sdtmCtVersions = new List<string>();

        if (P21ConfigStore.IsAvailable())
        {
            foreach (var engine in P21ConfigStore.GetEngines())
            {
                if (!engines.Contains(engine.Name))
                    engines.Add(engine.Name);

                var standards = new List<string>();
                foreach (var fileName in engine.Files)
                {
                    if (string.IsNullOrWhiteSpace(fileName) ||
                        !fileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
                        fileName.StartsWith("Define", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var displayName = Path.GetFileNameWithoutExtension(fileName);
                    if (!standards.Contains(displayName))
                        standards.Add(displayName);
                }

                dataStandardsByEngine[engine.Name] = SortDataStandards(standards);
            }

            foreach (var version in P21ConfigStore.GetSdtmCtVersions())
            {
                if (!string.IsNullOrWhiteSpace(version) &&
                    !sdtmCtVersions.Contains(version))
                {
                    sdtmCtVersions.Add(version);
                }
            }

            if (engines.Count == 0)
                engines.Add(ProjectConfig.DefaultValidationEngine);
            if (!dataStandardsByEngine.ContainsKey(ProjectConfig.DefaultValidationEngine))
                dataStandardsByEngine[ProjectConfig.DefaultValidationEngine] = [ProjectConfig.DefaultDataStandardVersion];
            if (sdtmCtVersions.Count == 0)
                sdtmCtVersions.Add(ProjectConfig.DefaultSdtmCtVersion);

            return new DefineValidationOptions(engines, dataStandardsByEngine, sdtmCtVersions);
        }

        var configPath = Path.Combine(AppContext.BaseDirectory, "configs", "config.json");
        if (File.Exists(configPath))
        {
            try
            {
                using var stream = File.OpenRead(configPath);
                using var document = JsonDocument.Parse(stream);
                var root = document.RootElement;

                if (root.TryGetProperty("engines", out var enginesElement) &&
                    enginesElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var engineElement in enginesElement.EnumerateArray())
                    {
                        var name = engineElement.TryGetProperty("name", out var nameProp)
                            ? nameProp.GetString()
                            : null;
                        if (string.IsNullOrWhiteSpace(name))
                            continue;

                        var filter = engineElement.TryGetProperty("filter", out var filterProp)
                            ? filterProp.GetString()
                            : null;

                        if (!engines.Contains(name, StringComparer.Ordinal))
                            engines.Add(name);

                        var standards = new List<string>();
                        if (engineElement.TryGetProperty("configs", out var configsProp) &&
                            configsProp.ValueKind == JsonValueKind.Array)
                        {
                            var filterSuffix = string.IsNullOrWhiteSpace(filter)
                                ? null
                                : $"({filter}).xml";

                            foreach (var cfg in configsProp.EnumerateArray())
                            {
                                var fileName = cfg.GetString();
                                if (string.IsNullOrWhiteSpace(fileName) ||
                                    !fileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
                                    fileName.StartsWith("Define", StringComparison.OrdinalIgnoreCase))
                                {
                                    continue;
                                }

                                if (filterSuffix != null &&
                                    !fileName.EndsWith(filterSuffix, StringComparison.OrdinalIgnoreCase))
                                {
                                    continue;
                                }

                                var displayName = Path.GetFileNameWithoutExtension(fileName);
                                if (!standards.Contains(displayName, StringComparer.Ordinal))
                                    standards.Add(displayName);
                            }
                        }

                        dataStandardsByEngine[name] = SortDataStandards(standards);
                    }
                }

                if (root.TryGetProperty("dictionaries", out var dictsElement) &&
                    dictsElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var dict in dictsElement.EnumerateArray())
                    {
                        var dictName = dict.TryGetProperty("name", out var nameProp)
                            ? nameProp.GetString()
                            : null;
                        if (!string.Equals(dictName, "SDTM", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (dict.TryGetProperty("versions", out var versionsProp) &&
                            versionsProp.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var ver in versionsProp.EnumerateArray())
                            {
                                var version = ver.GetString();
                                if (!string.IsNullOrWhiteSpace(version) &&
                                    !sdtmCtVersions.Contains(version, StringComparer.Ordinal))
                                {
                                    sdtmCtVersions.Add(version);
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
                // Fall back to defaults below if config.json cannot be parsed.
            }
        }

        if (engines.Count == 0)
            engines.Add(ProjectConfig.DefaultValidationEngine);
        if (!dataStandardsByEngine.ContainsKey(ProjectConfig.DefaultValidationEngine))
            dataStandardsByEngine[ProjectConfig.DefaultValidationEngine] = [ProjectConfig.DefaultDataStandardVersion];
        if (sdtmCtVersions.Count == 0)
            sdtmCtVersions.Add(ProjectConfig.DefaultSdtmCtVersion);

        return new DefineValidationOptions(engines, dataStandardsByEngine, sdtmCtVersions);
    }

    private static IReadOnlyList<string> SortDataStandards(List<string> standards)
    {
        return standards
            .OrderBy(static item => item.StartsWith("SDTM-IG", StringComparison.OrdinalIgnoreCase) ? 0
                : item.StartsWith("ADaM-IG", StringComparison.OrdinalIgnoreCase) ? 1
                : 2)
            .ThenByDescending(static item => item, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

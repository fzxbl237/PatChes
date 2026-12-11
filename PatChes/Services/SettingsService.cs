using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using PatChes.Services.Interface;

namespace PatChes.Services;

public class SettingsService : ISettingsService
{
    private readonly string _settingsFilePath;
    private readonly SemaphoreSlim _saveLock = new(1);
    private Dictionary<string, JsonElement> _settings = new();

    public SettingsService()
        : this(ResolveDefaultSettingsPath())
    {
    }

    internal SettingsService(string settingsFilePath)
    {
        var directory = Path.GetDirectoryName(settingsFilePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        _settingsFilePath = settingsFilePath;
        LoadSettings();
    }

    private static string ResolveDefaultSettingsPath()
    {
        var appFolder = App.GetDataDirectoryOverride() ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CdiscDataset");
        return Path.Combine(appFolder, "settings.json");
    }

    private void LoadSettings()
    {
        if (!File.Exists(_settingsFilePath))
            return;

        try
        {
            var json = File.ReadAllText(_settingsFilePath);
            _settings = JsonSerializer.Deserialize(json, SettingsJsonContext.Default.DictionaryStringJsonElement) ?? new();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _settings = new();
        }
    }

    internal string? GetString(string key) =>
        _settings.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public Task<T?> GetAsync<T>(string key)
    {
        if (_settings.TryGetValue(key, out var value) && value.ValueKind != JsonValueKind.Null)
            return Task.FromResult(value.Deserialize(GetTypeInfo<T>()));

        return Task.FromResult(default(T));
    }

    public Task SetAsync<T>(string key, T value)
    {
        _settings[key] = JsonSerializer.SerializeToElement(value, GetTypeInfo<T>());
        return Task.CompletedTask;
    }

    public async Task SaveAsync()
    {
        await _saveLock.WaitAsync();
        try
        {
            var json = JsonSerializer.Serialize(_settings, SettingsJsonContext.Default.DictionaryStringJsonElement);
            await File.WriteAllTextAsync(_settingsFilePath, json);
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private static JsonTypeInfo<T> GetTypeInfo<T>() =>
        (JsonTypeInfo<T>?)SettingsJsonContext.Default.GetTypeInfo(typeof(T))
        ?? throw new NotSupportedException($"No settings serializer is registered for {typeof(T)}.");
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Dictionary<string, JsonElement>))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(int?))]
[JsonSerializable(typeof(string))]
internal partial class SettingsJsonContext : JsonSerializerContext;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;

namespace PatChes.Services;

internal sealed record P21EngineInfo(string Name, string Version, string Agency, IReadOnlyList<string> Files);

/// <summary>
/// Reads deduplicated Pinnacle21 XML validation configurations and engine metadata from cdisc_setting.db
/// without requiring extracted XML files on disk.
/// </summary>
internal static class P21ConfigStore
{
    public const string DefineTerminologyVersion = "data/CDISC/Define-XML/2.1.0";
    public const string DefineTerminologyFileName = "Define-XML Terminology.odm.xml";
    private const int ChunkSize = 512;

    private static readonly object CacheLock = new();
    private static string? _cachedDbPath;
    private static Catalog? _cachedCatalog;

    public static string DefaultDatabasePath => Path.Combine(AppContext.BaseDirectory, "Assets", "cdisc_setting.db");

    public static bool IsAvailable(string? dbPath = null) => GetCatalog(dbPath) is not null;

    public static IReadOnlyList<P21EngineInfo> GetEngines(string? dbPath = null) =>
        GetCatalog(dbPath)?.Engines ?? [];

    public static bool HasConfig(string version, string fileName, string? dbPath = null) =>
        GetCatalog(dbPath)?.TryGetFileId(version, fileName, out _) == true;

    public static bool HasDefineTerminology(string? dbPath = null) =>
        HasConfig(DefineTerminologyVersion, DefineTerminologyFileName, dbPath);

    public static IReadOnlyList<string> GetSdtmCtVersions(string? dbPath = null) =>
        GetVersionColumn("sdtm_ct_version", "version_date", dbPath);

    public static IReadOnlyList<string> GetDictionaryVersions(string tableName, string? dbPath = null) =>
        GetVersionColumn(tableName, "version", dbPath);

    private static IReadOnlyList<string> GetVersionColumn(string tableName, string columnName, string? dbPath)
    {
        var path = dbPath ?? DefaultDatabasePath;
        if (!File.Exists(path))
            return [];

        using var connection = OpenReadOnly(path);
        if (!TableExists(connection, tableName))
            return [];

        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {columnName} FROM {tableName} WHERE bit_index IS NOT NULL ORDER BY {columnName} DESC";
        using var reader = command.ExecuteReader();
        var versions = new List<string>();
        while (reader.Read())
        {
            if (!reader.IsDBNull(0))
                versions.Add(reader.GetString(0));
        }

        return versions;
    }

    public static XDocument? TryLoadDocument(string version, string fileName, string? dbPath = null)
    {
        var path = dbPath ?? DefaultDatabasePath;
        var catalog = GetCatalog(path);
        if (catalog is null || !catalog.TryGetFileId(version, fileName, out var fileId))
            return null;

        return LoadDocumentById(path, catalog, fileId);
    }

    /// <summary>
    /// Resolves a configuration path (e.g. ".../configs/2508.1/SDTM-IG 3.4 (FDA).xml" or
    /// ".../configs/data/CDISC/Define-XML/2.1.0/Define-XML Terminology.odm.xml") from cdisc_setting.db.
    /// Returns null if the path does not match a bundled DB configuration so callers can fall back to disk.
    /// </summary>
    public static XDocument? TryLoadByPath(string? configPath, string? dbPath = null)
    {
        if (string.IsNullOrWhiteSpace(configPath))
            return null;

        var path = dbPath ?? DefaultDatabasePath;
        var catalog = GetCatalog(path);
        if (catalog is null)
            return null;

        var normalized = configPath.Replace('\\', '/');
        if (catalog.TryMatchPath(normalized, out var fileId))
            return LoadDocumentById(path, catalog, fileId);

        return null;
    }

    private static Catalog? GetCatalog(string? dbPath)
    {
        var path = dbPath ?? DefaultDatabasePath;
        if (!File.Exists(path))
            return null;

        lock (CacheLock)
        {
            if (_cachedCatalog is not null && string.Equals(_cachedDbPath, path, StringComparison.OrdinalIgnoreCase))
                return _cachedCatalog;

            using var connection = OpenReadOnly(path);
            if (!TableExists(connection, "p21_config_file") ||
                !TableExists(connection, "p21_engine") ||
                !TableExists(connection, "p21_pool_chunk"))
            {
                return null;
            }

            var namespaces = new Dictionary<int, XNamespace>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "SELECT id, uri FROM p21_namespace ORDER BY id";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var id = reader.GetInt32(0);
                    var uri = reader.GetString(1);
                    namespaces[id] = string.IsNullOrEmpty(uri) ? XNamespace.None : XNamespace.Get(uri);
                }
            }

            var fileByKey = new Dictionary<(string Version, string FileName), int>(VersionFileComparer.Instance);
            var fileEntries = new List<(string Suffix, int FileId)>();
            var filesById = new Dictionary<int, (string Version, string FileName)>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "SELECT id, version, file_name FROM p21_config_file";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var id = reader.GetInt32(0);
                    var version = reader.GetString(1);
                    var fileName = reader.GetString(2);
                    fileByKey[(version, fileName)] = id;
                    filesById[id] = (version, fileName);
                    fileEntries.Add(($"{version}/{fileName}", id));
                }
            }

            // Sort longest suffix first so "data/CDISC/Define-XML/2.1.0/..." matches unambiguously.
            fileEntries.Sort((a, b) => b.Suffix.Length.CompareTo(a.Suffix.Length));

            var engineConfigs = new Dictionary<int, List<string>>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "SELECT engine_id, config_file_id FROM p21_engine_config ORDER BY engine_id, sort_order";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var engineId = reader.GetInt32(0);
                    var fileId = reader.GetInt32(1);
                    if (!filesById.TryGetValue(fileId, out var file))
                        continue;
                    if (!engineConfigs.TryGetValue(engineId, out var list))
                        engineConfigs[engineId] = list = [];
                    list.Add(file.FileName);
                }
            }

            var engines = new List<P21EngineInfo>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "SELECT id, name, version, agency FROM p21_engine ORDER BY sort_order";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var id = reader.GetInt32(0);
                    var name = reader.GetString(1);
                    var version = reader.GetString(2);
                    var agency = reader.GetString(3);
                    var files = engineConfigs.TryGetValue(id, out var list) ? (IReadOnlyList<string>)list : [];
                    engines.Add(new P21EngineInfo(name, version, agency, files));
                }
            }

            _cachedDbPath = path;
            _cachedCatalog = new Catalog(namespaces, fileByKey, fileEntries, engines);
            return _cachedCatalog;
        }
    }

    private static XDocument LoadDocumentById(string dbPath, Catalog catalog, int fileId)
    {
        using var connection = OpenReadOnly(dbPath);
        string rootTag;
        string rootAttrsJson;
        string nsDeclsJson;
        byte[] manifestZ;

        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT root_tag, root_attrs_json, ns_decls_json, manifest_z FROM p21_config_file WHERE id = @id";
            cmd.Parameters.AddWithValue("@id", fileId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                throw new InvalidDataException($"P21 configuration file id {fileId} was not found.");
            rootTag = reader.GetString(0);
            rootAttrsJson = reader.GetString(1);
            nsDeclsJson = reader.GetString(2);
            manifestZ = (byte[])reader.GetValue(3);
        }

        var root = new XElement(catalog.DecodeName(rootTag));

        using (var nsDoc = JsonDocument.Parse(nsDeclsJson))
        {
            foreach (var decl in nsDoc.RootElement.EnumerateArray())
            {
                var prefix = decl[0].GetString() ?? "";
                var nsId = decl[1].GetInt32();
                if (prefix.Equals("xml", StringComparison.OrdinalIgnoreCase))
                    continue;
                var uri = catalog.GetNamespace(nsId).NamespaceName;
                if (string.IsNullOrEmpty(uri))
                    continue;
                root.Add(string.IsNullOrEmpty(prefix)
                    ? new XAttribute("xmlns", uri)
                    : new XAttribute(XNamespace.Xmlns + prefix, uri));
            }
        }

        using (var attrsDoc = JsonDocument.Parse(rootAttrsJson))
            AddAttributes(root, attrsDoc.RootElement, catalog);

        var poolReader = new PoolReader(connection);
        var manifestBytes = DecompressZlib(manifestZ);
        using var manifestDoc = JsonDocument.Parse(manifestBytes);

        foreach (var study in manifestDoc.RootElement.EnumerateArray())
        {
            var studyElement = new XElement(catalog.DecodeName(study.GetProperty("t").GetString()!));
            AddAttributes(studyElement, study.GetProperty("a"), catalog);

            foreach (var child in study.GetProperty("c").EnumerateArray())
            {
                var kind = child[0].GetString();
                var payload = child[1];
                if (kind == "node")
                {
                    studyElement.Add(BuildElement(payload, catalog));
                    continue;
                }

                var mdv = new XElement(catalog.DecodeName(payload.GetProperty("t").GetString()!));
                AddAttributes(mdv, payload.GetProperty("a"), catalog);

                var items = ReadIntArray(payload.GetProperty("i"));
                var igs = ReadIntArray(payload.GetProperty("g"));
                var others = ReadIntArray(payload.GetProperty("o"));
                var rulesSections = payload.GetProperty("r");

                int itemIdx = 0, igIdx = 0, otherIdx = 0;
                foreach (var run in payload.GetProperty("seq").EnumerateArray())
                {
                    var runKind = run[0].GetString();
                    var runVal = run[1].GetInt32();
                    switch (runKind)
                    {
                        case "i":
                            for (var k = 0; k < runVal; k++)
                                mdv.Add(poolReader.BuildElement("itemdef", items[itemIdx++], catalog));
                            break;
                        case "o":
                            for (var k = 0; k < runVal; k++)
                                mdv.Add(poolReader.BuildElement("other", others[otherIdx++], catalog));
                            break;
                        case "r":
                        {
                            var sec = rulesSections[runVal];
                            var rulesElem = new XElement(catalog.DecodeName(sec.GetProperty("t").GetString()!));
                            AddAttributes(rulesElem, sec.GetProperty("a"), catalog);
                            foreach (var rid in sec.GetProperty("ids").EnumerateArray())
                                rulesElem.Add(poolReader.BuildElement("rule", rid.GetInt32(), catalog));
                            mdv.Add(rulesElem);
                            break;
                        }
                        case "g":
                            for (var k = 0; k < runVal; k++)
                                mdv.Add(BuildItemGroup(igs[igIdx++], poolReader, catalog));
                            break;
                    }
                }

                studyElement.Add(mdv);
            }

            root.Add(studyElement);
        }

        return new XDocument(root);
    }

    private static XElement BuildItemGroup(int igId, PoolReader poolReader, Catalog catalog)
    {
        using var igDoc = poolReader.ParseEntry("ig", igId);
        var igArr = igDoc.RootElement;
        var metaId = igArr[0].GetInt32();
        var itemListId = igArr[1].GetInt32();
        var ruleListId = igArr[2].GetInt32();

        using var metaDoc = poolReader.ParseEntry("ig_meta", metaId);
        var metaArr = metaDoc.RootElement;
        var igElem = new XElement(catalog.DecodeName(metaArr[0].GetString()!));
        AddAttributes(igElem, metaArr[1], catalog);
        var metaChildren = metaArr[2];

        using var itemListDoc = poolReader.ParseEntry("itemref_list", itemListId);
        var itemRefIds = ReadIntArray(itemListDoc.RootElement);
        using var ruleListDoc = poolReader.ParseEntry("ruleref_list", ruleListId);
        var ruleRefIds = ReadIntArray(ruleListDoc.RootElement);

        if (igArr.GetArrayLength() == 4)
        {
            int mcIdx = 0, irIdx = 0, rrIdx = 0, seq = 1;
            foreach (var run in igArr[3].EnumerateArray())
            {
                var rk = run[0].GetString();
                var rcnt = run[1].GetInt32();
                switch (rk)
                {
                    case "mc":
                        for (var k = 0; k < rcnt; k++)
                            igElem.Add(BuildElement(metaChildren[mcIdx++], catalog));
                        break;
                    case "ir":
                        for (var k = 0; k < rcnt; k++)
                        {
                            var irElem = poolReader.BuildElement("itemref", itemRefIds[irIdx++], catalog);
                            if (irElem.Attribute("OrderNumber") is null)
                                irElem.Add(new XAttribute("OrderNumber", seq.ToString()));
                            igElem.Add(irElem);
                            seq++;
                        }
                        break;
                    case "rr":
                        for (var k = 0; k < rcnt; k++)
                            igElem.Add(poolReader.BuildElement("ruleref", ruleRefIds[rrIdx++], catalog));
                        break;
                }
            }
        }
        else
        {
            foreach (var mc in metaChildren.EnumerateArray())
                igElem.Add(BuildElement(mc, catalog));

            for (var i = 0; i < itemRefIds.Length; i++)
            {
                var irElem = poolReader.BuildElement("itemref", itemRefIds[i], catalog);
                if (irElem.Attribute("OrderNumber") is null)
                    irElem.Add(new XAttribute("OrderNumber", (i + 1).ToString()));
                igElem.Add(irElem);
            }

            foreach (var rrid in ruleRefIds)
                igElem.Add(poolReader.BuildElement("ruleref", rrid, catalog));
        }

        return igElem;
    }

    private static XElement BuildElement(JsonElement node, Catalog catalog)
    {
        var elem = new XElement(catalog.DecodeName(node[0].GetString()!));
        AddAttributes(elem, node[1], catalog);
        var len = node.GetArrayLength();
        if (len == 3)
        {
            var third = node[2];
            if (third.ValueKind == JsonValueKind.String)
                elem.Value = third.GetString()!;
            else
                foreach (var child in third.EnumerateArray())
                    elem.Add(BuildElement(child, catalog));
        }
        else if (len == 4)
        {
            foreach (var child in node[2].EnumerateArray())
                elem.Add(BuildElement(child, catalog));
            elem.Add(new XText(node[3].GetString()!));
        }

        return elem;
    }

    private static void AddAttributes(XElement element, JsonElement attrs, Catalog catalog)
    {
        foreach (var prop in attrs.EnumerateObject())
            element.SetAttributeValue(catalog.DecodeName(prop.Name), prop.Value.GetString() ?? "");
    }

    private static int[] ReadIntArray(JsonElement element)
    {
        var count = element.GetArrayLength();
        if (count == 0)
            return [];
        var result = new int[count];
        var i = 0;
        foreach (var item in element.EnumerateArray())
            result[i++] = item.GetInt32();
        return result;
    }

    private static byte[] DecompressZlib(byte[] compressed)
    {
        using var input = new MemoryStream(compressed, writable: false);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }

    private static SqliteConnection OpenReadOnly(string dbPath)
    {
        var connection = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
        connection.Open();
        return connection;
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = @name LIMIT 1";
        cmd.Parameters.AddWithValue("@name", tableName);
        return cmd.ExecuteScalar() is not null;
    }

    private sealed class PoolReader(SqliteConnection connection)
    {
        private readonly Dictionary<(string Pool, int ChunkId), string[]> _chunks = [];

        public JsonDocument ParseEntry(string pool, int id) =>
            JsonDocument.Parse(GetLine(pool, id));

        public XElement BuildElement(string pool, int id, Catalog catalog)
        {
            using var doc = ParseEntry(pool, id);
            return P21ConfigStore.BuildElement(doc.RootElement, catalog);
        }

        private string GetLine(string pool, int id)
        {
            var chunkId = id / ChunkSize;
            var offset = id % ChunkSize;
            if (!_chunks.TryGetValue((pool, chunkId), out var lines))
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT data_z FROM p21_pool_chunk WHERE pool = @pool AND chunk_id = @chunk";
                cmd.Parameters.AddWithValue("@pool", pool);
                cmd.Parameters.AddWithValue("@chunk", chunkId);
                var blob = (byte[]?)cmd.ExecuteScalar()
                    ?? throw new InvalidDataException($"Missing pool chunk {pool}[{chunkId}] in cdisc_setting.db.");
                lines = Encoding.UTF8.GetString(DecompressZlib(blob)).Split('\n');
                _chunks[(pool, chunkId)] = lines;
            }

            return lines[offset];
        }
    }

    private sealed class Catalog(
        Dictionary<int, XNamespace> namespaces,
        Dictionary<(string Version, string FileName), int> filesByKey,
        List<(string Suffix, int FileId)> suffixes,
        IReadOnlyList<P21EngineInfo> engines)
    {
        public IReadOnlyList<P21EngineInfo> Engines { get; } = engines;

        public bool TryGetFileId(string version, string fileName, out int fileId) =>
            filesByKey.TryGetValue((version, fileName), out fileId);

        public bool TryMatchPath(string normalizedPath, out int fileId)
        {
            foreach (var (suffix, id) in suffixes)
            {
                if (normalizedPath.Equals(suffix, StringComparison.OrdinalIgnoreCase) ||
                    (normalizedPath.Length > suffix.Length &&
                     normalizedPath[^suffix.Length..].Equals(suffix, StringComparison.OrdinalIgnoreCase) &&
                     normalizedPath[^(suffix.Length + 1)] == '/'))
                {
                    fileId = id;
                    return true;
                }
            }

            fileId = 0;
            return false;
        }

        public XNamespace GetNamespace(int id) =>
            namespaces.TryGetValue(id, out var ns) ? ns : XNamespace.None;

        public XName DecodeName(string encoded)
        {
            var sep = encoded.IndexOf(':');
            if (sep <= 0)
                return XName.Get(encoded);
            var nsId = int.Parse(encoded.AsSpan(0, sep));
            return GetNamespace(nsId) + encoded[(sep + 1)..];
        }
    }

    private sealed class VersionFileComparer : IEqualityComparer<(string Version, string FileName)>
    {
        public static readonly VersionFileComparer Instance = new();

        public bool Equals((string Version, string FileName) x, (string Version, string FileName) y) =>
            string.Equals(x.Version, y.Version, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.FileName, y.FileName, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Version, string FileName) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Version),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.FileName));
    }
}

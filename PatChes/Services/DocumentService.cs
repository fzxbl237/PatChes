using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Models.Settings;
using PatChes.Services.Interface;
using SqlSugar;
using static PatChes.Services.VariableService;

namespace PatChes.Services;

public class DocumentService(ISqlSugarClient sqlSugar, ICurrentProjectService currentProjectService, ILookupStore lookupStore) : IDocumentService
{
    private (int ProjectId, CdiscDataType DataType) GetCurrentProjectContext()
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;
        return (projectId, dataType);
    }

    internal const string DocumentColumns = """
        d.Id AS DocumentRowId, d.UniqueId, d.Title, d.Href, d.ProjectId, d.CdiscDataType, d.HasErrors
        """;

    internal static Document ReadDocument(IDataRecord row, int start, int id) => new()
    {
        Id = id,
        UniqueId = GetStringOrNull(row, start + 1),
        Title = GetStringOrNull(row, start + 2),
        Href = GetStringOrNull(row, start + 3),
        ProjectId = row.GetInt32(start + 4),
        CdiscDataType = (CdiscDataType)row.GetInt32(start + 5),
        HasErrors = GetBooleanOrDefault(row, start + 6)
    };

    public async Task<List<DocumentDto>> GetAllDocumentDtosAsync()
    {
        const string sql = $"""
            SELECT {DocumentColumns}
            FROM [Document] AS d
            WHERE d.ProjectId = @projectId AND d.CdiscDataType = @dataType
            ORDER BY d.Id
            """;
        var (projectId, dataType) = GetCurrentProjectContext();
        using var reader = await OpenProjectMetadataReaderAsync(sqlSugar, sql, projectId, dataType);
        var documents = new List<DocumentDto>();
        while (reader.Read())
        {
            documents.Add(new DocumentDto
            {
                Id = reader.GetInt32(0),
                UniqueId = GetStringOrNull(reader, 1),
                Title = GetStringOrNull(reader, 2),
                Href = GetStringOrNull(reader, 3),
                ProjectId = reader.GetInt32(4),
                CdiscDataType = (CdiscDataType)reader.GetInt32(5),
                HasErrors = GetBooleanOrDefault(reader, 6)
            });
        }
        return documents;
    }

    public async Task<List<DocumentDto>> GetAllDocumentDtosWithoutErrorAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<Document>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && !x.HasErrors)
            .Select<DocumentDto>()
            .ToListAsync();
    }

    public async Task<Dictionary<string, DocumentDto>> GetAllDocumentDtosWithoutErrorDictionaryAsync()
    {
        var documents = await GetAllDocumentDtosWithoutErrorAsync();
        return documents.ToUniqueDictionary(o => o.UniqueId);
    }

    public async Task<List<Document>> GetAllDocumentsWithoutErrorAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<Document>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && !x.HasErrors)
            .ToListAsync();
    }

    public async Task<List<Document>> GetAllDocumentsAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<Document>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType)
            .ToListAsync();
    }

    public async Task<Dictionary<string, string>> ConfirmDocumentReferenceAsync(DocumentDto document)
    {
        var references = new Dictionary<string, string>();
        var comments = await sqlSugar.Queryable<Comment>()
            .Where(x => x.ProjectId == document.ProjectId && x.CdiscDataType == document.CdiscDataType && x.DocumentId == document.Id)
            .Select(x => x.UniqueId)
            .ToListAsync();
        var methods = await sqlSugar.Queryable<Method>()
            .Where(x => x.ProjectId == document.ProjectId && x.CdiscDataType == document.CdiscDataType && x.DocumentId == document.Id)
            .Select(x => x.UniqueId)
            .ToListAsync();

        if (comments.Count > 0) references.Add("Comments", string.Join(", ", comments));
        if (methods.Count > 0) references.Add("Methods", string.Join(", ", methods));
        return references;
    }

    public async Task<int> DeleteDocumentAsync(Document? document, bool clearReferences = true)
    {
        if (document == null)
            return 0;

        return await DeleteDocumentsAsync([document.ToDto()], clearReferences);
    }

    public async Task<int> DeleteDocumentDtoAsync(DocumentDto? document, bool clearReferences = true)
    {
        if (document == null)
            return 0;

        return await DeleteDocumentsAsync([document], clearReferences);
    }

    public async Task<int> DeleteDocumentsAsync(IReadOnlyList<DocumentDto> documents, bool clearReferences = true)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var ids = ReferenceDeletionBatch.NormalizeIds(documents
            .Where(document => document.CdiscDataType == dataType &&
                               (document.ProjectId == 0 || document.ProjectId == projectId))
            .Select(document => document.Id));
        if (projectId <= 0 || ids.Count == 0)
            return 0;

        var deleted = await ReferenceDeletionBatch.ExecuteInProjectTransactionAsync(sqlSugar, async projectDb =>
        {
            var total = 0;
            foreach (var batch in ReferenceDeletionBatch.ChunkIds(ids))
            {
                var validIds = await projectDb.Queryable<Document>()
                    .Where(document => document.ProjectId == projectId && document.CdiscDataType == dataType &&
                                       batch.Contains(document.Id))
                    .Select(document => document.Id)
                    .ToListAsync();
                if (validIds.Count == 0)
                    continue;

                if (clearReferences)
                {
                    foreach (var referenceBatch in ReferenceDeletionBatch.ChunkIds(validIds))
                    {
                        await projectDb.Updateable<Comment>()
                            .SetColumns(comment => new Comment { DocumentId = 0, DocumentUniqueId = string.Empty, Pages = string.Empty })
                            .Where(comment => comment.ProjectId == projectId && comment.CdiscDataType == dataType &&
                                              referenceBatch.Contains(comment.DocumentId))
                            .ExecuteCommandAsync();
                        await projectDb.Updateable<Method>()
                            .SetColumns(method => new Method { DocumentId = 0, DocumentUniqueId = string.Empty, Pages = string.Empty })
                            .Where(method => method.ProjectId == projectId && method.CdiscDataType == dataType &&
                                             referenceBatch.Contains(method.DocumentId))
                            .ExecuteCommandAsync();
                    }
                }

                total += await projectDb.Deleteable<Document>()
                    .Where(document => document.ProjectId == projectId && document.CdiscDataType == dataType &&
                                       validIds.Contains(document.Id))
                    .ExecuteCommandAsync();
            }
            return total;
        });

        if (deleted > 0)
            await lookupStore.RefreshAsync(LookupKind.Document);
        return deleted;
    }

    public async Task<Document> InsertDocumentAsync(Document document)
    {
        var entity = await sqlSugar.Insertable(document).ExecuteReturnEntityAsync();
        await lookupStore.RefreshAsync(LookupKind.Document);
        return entity;
    }

    public async Task<DocumentDto> InsertDocumentAsync(DocumentDto documentDto)
    {
        var document = documentDto.ToEntity();
        var entity = await InsertDocumentAsync(document);
        return entity.ToDto();
    }

    public async Task<int> UpdateDocumentAsync(Document document)
    {
        var result = await sqlSugar.Updateable(document).ExecuteCommandAsync();
        await lookupStore.RefreshAsync(LookupKind.Document);
        return result;
    }

    public async Task<int> UpdateDocumentAsync(DocumentDto document)
    {
        var doc = document.ToEntity();
        var result = await sqlSugar.Updateable(doc).ExecuteCommandAsync();
        await lookupStore.RefreshAsync(LookupKind.Document);
        return result;
    }

    public async Task<List<TemplateDocument>> GetAvailableSettingDocumentsAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        if (projectId == 0)
            return [];

        var existingUniqueIds = await sqlSugar.Queryable<Document>()
            .Where(document => document.ProjectId == projectId && document.CdiscDataType == dataType)
            .Select(document => document.UniqueId)
            .ToListAsync();

        return await sqlSugar.AsTenant().QueryableWithAttr<TemplateDocument>()
            .Where(document => document.CdiscDataType == dataType &&
                               !string.IsNullOrWhiteSpace(document.UniqueId) &&
                               !existingUniqueIds.Contains(document.UniqueId))
            .ToListAsync();
    }

    public async Task<int> ImportSettingDocumentsAsync(IReadOnlyList<int> templateDocumentIds)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var templateIds = templateDocumentIds.Distinct().ToList();
        if (projectId == 0 || templateIds.Count == 0)
            return 0;

        var existingUniqueIds = await sqlSugar.Queryable<Document>()
            .Where(document => document.ProjectId == projectId && document.CdiscDataType == dataType)
            .Select(document => document.UniqueId)
            .ToListAsync();

        var templates = await sqlSugar.AsTenant().QueryableWithAttr<TemplateDocument>()
            .Where(document => templateIds.Contains(document.Id) &&
                               document.CdiscDataType == dataType &&
                               !string.IsNullOrWhiteSpace(document.UniqueId) &&
                               !existingUniqueIds.Contains(document.UniqueId))
            .ToListAsync();

        if (templates.Count == 0)
            return 0;

        var documents = templates.Select(template => new Document
        {
            UniqueId = template.UniqueId,
            Title = template.Title,
            Href = template.Href,
            ProjectId = projectId,
            CdiscDataType = dataType
        }).ToList();

        var result = await sqlSugar.Insertable(documents).ExecuteCommandAsync();
        await lookupStore.RefreshAsync(LookupKind.Document);
        return result;
    }

    public async Task<int> SaveDocumentsAsync(List<DocumentDto> documents)
    {
        var columns = new[] { "UniqueId", "Title", "Href", "HasErrors" };
        var saved = await SqliteMetadataBatchSave.SaveAsync(
            sqlSugar, currentProjectService, "Document", documents, columns,
            static row => [row.UniqueId, row.Title, row.Href, row.HasErrors]);
        if (saved > 0)
            await lookupStore.RefreshAsync(LookupKind.Document);
        return saved;
    }
}

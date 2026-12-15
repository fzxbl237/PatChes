using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services.Interface;
using SqlSugar;
using static PatChes.Services.DocumentService;
using static PatChes.Services.VariableService;

namespace PatChes.Services;

public class CommentService(ISqlSugarClient sqlSugar, IIssueService issueService, ICurrentProjectService currentProjectService, ILookupStore lookupStore) : ICommentService
{
    private (int ProjectId, CdiscDataType DataType) GetCurrentProjectContext()
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;
        return (projectId, dataType);
    }

    public async Task<List<CommentDto>> GetAllSdtmCommentsAsync()
    {
        var (projectId, _) = GetCurrentProjectContext();
        var comments = await sqlSugar.Queryable<Comment>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == CdiscDataType.Sdtm)
            .Includes(o=>o.Document)
            .Select<CommentDto>(o=> new CommentDto(){
                Document = o.Document
            },true).ToListAsync();
        //await RestoreCommentErrorsAsync(comments);
        return comments;
    }

    public async Task<List<CommentDto>> GetAllCommentDtosAsync()
    {
        const string sql = $"""
            SELECT {CommentColumns}, {DocumentColumns}
            FROM [Comment] AS c
            LEFT JOIN [Document] AS d ON d.Id = COALESCE(c.DocumentId, 0)
            WHERE c.ProjectId = @projectId AND c.CdiscDataType = @dataType
            ORDER BY c.Id
            """;
        var (projectId, dataType) = GetCurrentProjectContext();
        using var reader = await OpenProjectMetadataReaderAsync(sqlSugar, sql, projectId, dataType);
        var documents = new Dictionary<int, Document>();
        var documentColumn = reader.GetOrdinal("DocumentRowId");
        var comments = new List<CommentDto>();
        while (reader.Read())
        {
            comments.Add(new CommentDto
            {
                Id = reader.GetInt32(0),
                UniqueId = GetStringOrNull(reader, 1),
                Description = GetStringOrNull(reader, 2),
                DocumentId = GetInt32OrNull(reader, 3) ?? 0,
                DocumentUniqueId = GetStringOrNull(reader, 4),
                Pages = GetStringOrNull(reader, 5),
                HasErrors = GetBooleanOrDefault(reader, 6),
                CdiscDataType = (CdiscDataType)reader.GetInt32(7),
                ProjectId = reader.GetInt32(8),
                Document = ReadRelated(reader, documentColumn, documents, ReadDocument)
            });
        }
        return comments;
    }

    public async Task<List<CommentDto>> GetAllCommentDtosWithoutErrorAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<Comment>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && !x.HasErrors)
            .Select<CommentDto>()
            .ToListAsync();
    }

    public async Task<Dictionary<string, CommentDto>> GetAllCommentDtosWithoutErrorDictionaryAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<Comment>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && !x.HasErrors)
            .Select<CommentDto>()
            .ToDictionaryAsync<CommentDto>(o => o.UniqueId, o => o);
    }

    public async Task<bool> CommentExistsAsync(string commentUniqueId)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<Comment>().AnyAsync(x => x.ProjectId == projectId && x.CdiscDataType == dataType && x.UniqueId == commentUniqueId);
    }

    public async Task<List<Comment>> GetAllCommentsWithoutErrorAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<Comment>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && !x.HasErrors)
            .ToListAsync();
    }
    
    public async Task<List<Comment>> GetAllCommentsAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<Comment>().Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType).ToListAsync();
    }

    public async Task<Comment> UpdateCommentAsync(CommentDto comment)
    {
        var entity = comment.ToEntity();
        var result = await sqlSugar.Updateable(entity).ExecuteReturnEntityAsync();
        await lookupStore.RefreshAsync(LookupKind.Comment);
        return result;
    }

    public async Task<int> SaveCommentsAsync(List<CommentDto> comments)
    {
        var columns = new[]
        {
            "UniqueId", "Description", "DocumentId", "DocumentUniqueId", "Pages", "HasErrors"
        };
        var saved = await SqliteMetadataBatchSave.SaveAsync(
            sqlSugar, currentProjectService, "Comment", comments, columns,
            static row =>
            [row.UniqueId, row.Description, row.DocumentId, row.DocumentUniqueId, row.Pages, row.HasErrors],
            issueService: issueService);
        if (saved > 0)
            await lookupStore.RefreshAsync(LookupKind.Comment);
        return saved;
    }

    // TODO: Value Level
    public async Task<Dictionary<string, string>> ConfirmCommentRefenceAsync(Comment? comment)
    {
        var dictionary = new Dictionary<string, string>();
        if (comment == null) return dictionary;
        var datasets = await sqlSugar.Queryable<Dataset>()
            .Where(x => x.ProjectId == comment.ProjectId 
                        && x.CdiscDataType == comment.CdiscDataType
                        && x.CommentId == comment.Id)
            .Select(o => o.Name).ToListAsync();
        var variables = await sqlSugar.Queryable<Variable>()
            .Where(x => x.ProjectId == comment.ProjectId 
                        && x.CdiscDataType == comment.CdiscDataType
                        && x.CommentId == comment.Id)
            .Select(o => $"{o.DatasetName}.{o.VariableName}").ToListAsync();
        var codeLists = await sqlSugar.Queryable<CodeList>()
            .Where(x => x.ProjectId == comment.ProjectId && x.CdiscDataType == comment.CdiscDataType && x.CommentId == comment.Id)
            .Select(x => x.UniqueId).ToListAsync();
        var terms = await sqlSugar.Queryable<Term>()
            .Where(x => x.ProjectId == comment.ProjectId && x.CdiscDataType == comment.CdiscDataType && x.CommentId == comment.Id)
            .Select(x => x.Name).ToListAsync();
        var valueLevels = await sqlSugar.Queryable<ValueLevel>()
            .Where(x => x.ProjectId == comment.ProjectId && x.CdiscDataType == comment.CdiscDataType && x.CommentId == comment.Id)
            .Select(x => $"{x.Dataset}.{x.Variable}").ToListAsync();

        if (datasets.Count > 0) dictionary.Add("Datasets", string.Join(", ", datasets));
        if (variables.Count > 0) dictionary.Add("Variables", string.Join(", ", variables));
        if (codeLists.Count > 0) dictionary.Add("CodeLists", string.Join(", ", codeLists));
        if (terms.Count > 0) dictionary.Add("Terms", string.Join(", ", terms));
        if (valueLevels.Count > 0) dictionary.Add("ValueLevels", string.Join(", ", valueLevels));
        return dictionary;
    }

    public async Task<HashSet<int>> GetReferencedCommentIdsAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var datasetIds = await sqlSugar.Queryable<Dataset>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && x.CommentId > 0)
            .Select(x => x.CommentId)
            .Distinct()
            .ToListAsync();
        var variableIds = await sqlSugar.Queryable<Variable>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && x.CommentId > 0)
            .Select(x => x.CommentId)
            .Distinct()
            .ToListAsync();
        var codeListIds = await sqlSugar.Queryable<CodeList>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && x.CommentId > 0)
            .Select(x => x.CommentId)
            .Distinct()
            .ToListAsync();
        var termIds = await sqlSugar.Queryable<Term>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && x.CommentId > 0)
            .Select(x => x.CommentId)
            .Distinct()
            .ToListAsync();
        var valueLevelIds = await sqlSugar.Queryable<ValueLevel>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && x.CommentId > 0)
            .Select(x => x.CommentId)
            .Distinct()
            .ToListAsync();

        return datasetIds.Concat(variableIds).Concat(codeListIds).Concat(termIds).Concat(valueLevelIds).ToHashSet();
    }

    public async Task<int> DeleteCommentAsync(Comment? comment, bool clearReferences = true)
    {
        if (comment == null)
            return 0;

        return await DeleteCommentsAsync([comment], new Dictionary<int, bool> { [comment.Id] = clearReferences });
    }

    public async Task<int> DeleteCommentsAsync(IReadOnlyList<Comment> comments, IReadOnlyDictionary<int, bool>? clearReferencesById = null)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var ids = ReferenceDeletionBatch.NormalizeIds(comments
            .Where(comment => comment.CdiscDataType == dataType &&
                              (comment.ProjectId == 0 || comment.ProjectId == projectId))
            .Select(comment => comment.Id));
        if (projectId <= 0 || ids.Count == 0)
            return 0;

        var deleted = await ReferenceDeletionBatch.ExecuteInProjectTransactionAsync(sqlSugar, async projectDb =>
        {
            var total = 0;
            foreach (var batch in ReferenceDeletionBatch.ChunkIds(ids))
            {
                var validIds = await projectDb.Queryable<Comment>()
                    .Where(comment => comment.ProjectId == projectId && comment.CdiscDataType == dataType &&
                                      batch.Contains(comment.Id))
                    .Select(comment => comment.Id)
                    .ToListAsync();
                if (validIds.Count == 0)
                    continue;

                var clearIds = validIds.Where(id => ReferenceDeletionBatch.ShouldClearReferences(clearReferencesById, id)).ToList();
                foreach (var referenceBatch in ReferenceDeletionBatch.ChunkIds(clearIds))
                {
                    if (referenceBatch.Count == 0)
                        continue;
                    await projectDb.Updateable<Dataset>()
                        .SetColumns(dataset => new Dataset { CommentId = 0, CommentUniqueId = string.Empty })
                        .Where(dataset => dataset.ProjectId == projectId && dataset.CdiscDataType == dataType &&
                                          referenceBatch.Contains(dataset.CommentId))
                        .ExecuteCommandAsync();
                    await projectDb.Updateable<Variable>()
                        .SetColumns(variable => new Variable { CommentId = 0, CommentUniqueId = string.Empty })
                        .Where(variable => variable.ProjectId == projectId && variable.CdiscDataType == dataType &&
                                           referenceBatch.Contains(variable.CommentId))
                        .ExecuteCommandAsync();
                    await projectDb.Updateable<CodeList>()
                        .SetColumns(codeList => new CodeList { CommentId = 0, CommentUniqueId = string.Empty })
                        .Where(codeList => codeList.ProjectId == projectId && codeList.CdiscDataType == dataType &&
                                           referenceBatch.Contains(codeList.CommentId))
                        .ExecuteCommandAsync();
                    await projectDb.Updateable<Term>()
                        .SetColumns(term => new Term { CommentId = 0 })
                        .Where(term => term.ProjectId == projectId && term.CdiscDataType == dataType &&
                                       referenceBatch.Contains(term.CommentId))
                        .ExecuteCommandAsync();
                    await projectDb.Updateable<ValueLevel>()
                        .SetColumns(valueLevel => new ValueLevel { CommentId = 0, CommentUniqueId = string.Empty })
                        .Where(valueLevel => valueLevel.ProjectId == projectId && valueLevel.CdiscDataType == dataType &&
                                             referenceBatch.Contains(valueLevel.CommentId))
                        .ExecuteCommandAsync();
                }
                await projectDb.Deleteable<Issue>()
                    .Where(issue => issue.ProjectId == projectId && issue.CdiscDataType == dataType &&
                                    issue.EntityType == nameof(CommentDto) && validIds.Contains(issue.EntityId))
                    .ExecuteCommandAsync();
                total += await projectDb.Deleteable<Comment>()
                    .Where(comment => comment.ProjectId == projectId && comment.CdiscDataType == dataType &&
                                      validIds.Contains(comment.Id))
                    .ExecuteCommandAsync();
            }
            return total;
        });

        if (deleted > 0)
            await lookupStore.RefreshAsync(LookupKind.Comment);
        return deleted;
    }

    public async Task<Comment> InsertCommentAsync(Comment comment)
    {
        var entity = await sqlSugar.InsertNav(comment).Include(o=>o.Document).ExecuteReturnEntityAsync();
        await lookupStore.RefreshAsync(LookupKind.Comment);
        return entity;
    }

    public async Task<CommentDto> InsertCommentAsync(CommentDto commentDto)
    {
        var comment = commentDto.ToEntity();
        var entity = await InsertCommentAsync(comment);
        return entity.ToDto();
    }

    public async Task<Comment> UpdateCommentAsync(Comment comment)
    {
        var result = await sqlSugar.Updateable(comment).ExecuteReturnEntityAsync();
        await lookupStore.RefreshAsync(LookupKind.Comment);
        return result;
    }


    public List<CommentDto> GetAllSdtmComments()
    {
        var (projectId, _) = GetCurrentProjectContext();
        var comments = sqlSugar.Queryable<Comment>().Where(x => x.ProjectId == projectId && x.CdiscDataType == CdiscDataType.Sdtm).Select<CommentDto>().ToList();
        RestoreCommentErrorsAsync(comments).GetAwaiter().GetResult();
        return comments;
    }

    private async Task RestoreCommentErrorsAsync(IEnumerable<CommentDto> comments)
    {
        foreach (var comment in comments)
        {
            if (string.IsNullOrWhiteSpace(comment.UniqueId))
            {
                continue;
            }

            await issueService.RestoreErrorsAsync(comment, nameof(CommentDto), comment.Id,comment.ProjectId, comment.CdiscDataType);
        }
    }
}

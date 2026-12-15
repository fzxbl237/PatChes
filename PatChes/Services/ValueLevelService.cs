using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Collections;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services.Interface;
using SqlSugar;
using static PatChes.Services.VariableService;

namespace PatChes.Services;

public class ValueLevelService(ISqlSugarClient sqlSugar, IIssueService issueService, ICurrentProjectService currentProjectService) : IValueLevelService
{
    private (int ProjectId, CdiscDataType DataType) GetCurrentProjectContext()
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;
        return (projectId, dataType);
    }

    // The navigation query reads the same graph as Includes without its AOT materializer.
    private const string VariableColumns = """
        v.Id AS VariableRowId, v.ProjectId, v.CdiscDataType, v.DatasetId, v.[Order],
        v.DatasetName, v.VariableName, v.Label, v.DataType, v.Length, v.SignificantDigits,
        v.Format, v.Mandatory, v.AssignedValue, v.CodeListId, v.CodeListUniqueId,
        v.Common, v.Origin, v.Source, v.Pages, v.MethodId, v.MethodUniqueId,
        v.DictionaryId, v.DictionaryUniqueId, v.Predecessor, v.Role, v.HasNoData,
        v.CommentId, v.CommentUniqueId, v.Core, v.DefaultCodeList, v.DeveloperNotes, v.HasErrors
        """;

    private const string CodeListColumns = """
        l.Id AS CodeListRowId, l.UniqueId, l.CodeListRef, l.Name, l.Code, l.Type, l.Terminology,
        l.CommentId, l.CommentUniqueId, l.DeveloperNotes, l.HasErrors, l.CdiscDataType, l.ProjectId
        """;

    public async Task<List<ValueLevelDto>> GetAllValueLevelDtosAsync()
    {
        const string valueLevelSql = $"""
            SELECT x.Id, x.ProjectId, x.CdiscDataType, x.[Order], x.Dataset, x.DatasetId,
                   x.Variable, x.VariableId, x.WhereClause, x.Label, x.Type, x.Length, x.Digits,
                   x.Format, x.Mandatory, x.CodeListId, x.CodeListUniqueId, x.DictionaryId,
                   x.DictionaryUniqueId, x.Origin, x.Source, x.Pages, x.MethodId, x.MethodUniqueId,
                   x.Predecessor, x.CommentId, x.CommentUniqueId, x.DeveloperNotes, x.HasErrors,
                   c.Id AS CommentRowId, c.UniqueId, c.Description, c.DocumentId, c.DocumentUniqueId,
                   c.Pages, c.HasErrors, c.CdiscDataType, c.ProjectId,
                   m.Id AS MethodRowId, m.UniqueId, m.Name, m.Type, m.Description, m.ExpressionContext,
                   m.ExpressionCode, m.Pages, m.DocumentId, m.DocumentUniqueId, m.HasErrors,
                   m.HasUniqueIdDuplicate, m.HasNameDuplicate, m.CdiscDataType, m.ProjectId,
                   {CodeListColumns},
                   d.Id AS DictionaryRowId, d.UniqueId, d.Name, d.DataType, d.DictionaryName, d.Version,
                   d.HasErrors, d.CdiscDataType, d.ProjectId,
                   a.Id AS DatasetRowId, a.Name, a.Label, a.Class, a.SubClass, a.Structure, a.KeyVariables,
                   a.Standard, a.HasNoData, a.Repeating, a.ReferenceData, a.CommentId, a.CommentUniqueId,
                   a.DeveloperNotes, a.Language, a.IsTemplate, a.HasErrors, a.ProjectId, a.CdiscDataType,
                   {VariableColumns}
            FROM [ValueLevel] AS x
            LEFT JOIN [Comment] AS c ON c.Id = COALESCE(x.CommentId, 0)
            LEFT JOIN [Method] AS m ON m.Id = COALESCE(x.MethodId, 0)
            LEFT JOIN [CodeList] AS l ON l.Id = COALESCE(x.CodeListId, 0)
            LEFT JOIN [Dictionary] AS d ON d.Id = COALESCE(x.DictionaryId, 0)
            LEFT JOIN [Dataset] AS a ON a.Id = COALESCE(x.DatasetId, 0)
            LEFT JOIN [Variable] AS v ON v.Id = COALESCE(x.VariableId, 0)
            WHERE x.ProjectId = @projectId AND x.CdiscDataType = @dataType
            ORDER BY x.Id
            """;
        const string clauseSql = $"""
            SELECT w.Id, w.ValueLevelId, w.Variable, w.VariableId, w.Comparator, w.[Values],
                   {VariableColumns}, {CodeListColumns}
            FROM [WhereClause] AS w
            INNER JOIN [ValueLevel] AS x ON x.Id = w.ValueLevelId
            LEFT JOIN [Variable] AS v ON v.Id = COALESCE(w.VariableId, 0)
            LEFT JOIN [CodeList] AS l ON l.Id = COALESCE(v.CodeListId, 0)
            WHERE x.ProjectId = @projectId AND x.CdiscDataType = @dataType
            ORDER BY w.Id
            """;

        var (projectId, dataType) = GetCurrentProjectContext();
        var ado = sqlSugar.AsTenant().GetConnectionScope("project").Ado;
        var parameters = new[] { new SugarParameter("@projectId", projectId), new SugarParameter("@dataType", (int)dataType) };
        var valueLevels = new List<ValueLevelDto>();
        var byId = new Dictionary<int, ValueLevelDto>();
        using (var reader = await ado.GetDataReaderAsync(valueLevelSql, parameters))
        {
            var comments = new Dictionary<int, Comment>();
            var methods = new Dictionary<int, Method>();
            var codeLists = new Dictionary<int, CodeList>();
            var dictionaries = new Dictionary<int, Models.Dictionary>();
            var datasets = new Dictionary<int, Dataset>();
            var variables = new Dictionary<int, Variable>();
            var commentColumn = reader.GetOrdinal("CommentRowId");
            var methodColumn = reader.GetOrdinal("MethodRowId");
            var codeListColumn = reader.GetOrdinal("CodeListRowId");
            var dictionaryColumn = reader.GetOrdinal("DictionaryRowId");
            var datasetColumn = reader.GetOrdinal("DatasetRowId");
            var variableColumn = reader.GetOrdinal("VariableRowId");
            while (reader.Read())
            {
                var dto = new ValueLevelDto
                {
                    Id = reader.GetInt32(0),
                    ProjectId = reader.GetInt32(1),
                    CdiscDataType = (CdiscDataType)reader.GetInt32(2),
                    Order = GetInt32OrNull(reader, 3) ?? 0,
                    Dataset = GetStringOrNull(reader, 4),
                    DatasetId = GetInt32OrNull(reader, 5) ?? 0,
                    Variable = GetStringOrNull(reader, 6),
                    VariableId = GetInt32OrNull(reader, 7) ?? 0,
                    WhereClause = GetStringOrNull(reader, 8),
                    Label = GetStringOrNull(reader, 9),
                    Type = GetStringOrNull(reader, 10),
                    Length = GetInt32OrNull(reader, 11),
                    Digits = GetInt32OrNull(reader, 12),
                    Format = GetStringOrNull(reader, 13),
                    Mandatory = GetStringOrNull(reader, 14),
                    CodeListId = GetInt32OrNull(reader, 15) ?? 0,
                    CodeListUniqueId = GetStringOrNull(reader, 16),
                    DictionaryId = GetInt32OrNull(reader, 17) ?? 0,
                    DictionaryUniqueId = GetStringOrNull(reader, 18),
                    Origin = GetStringOrNull(reader, 19),
                    Source = GetStringOrNull(reader, 20),
                    Pages = GetStringOrNull(reader, 21),
                    MethodId = GetInt32OrNull(reader, 22) ?? 0,
                    MethodUniqueId = GetStringOrNull(reader, 23),
                    Predecessor = GetStringOrNull(reader, 24),
                    CommentId = GetInt32OrNull(reader, 25) ?? 0,
                    CommentUniqueId = GetStringOrNull(reader, 26),
                    DeveloperNotes = GetStringOrNull(reader, 27),
                    HasErrors = GetBooleanOrDefault(reader, 28),
                    Comment = ReadRelated(reader, commentColumn, comments, ReadComment),
                    Method = ReadRelated(reader, methodColumn, methods, ReadMethod),
                    CodeList = ReadRelated(reader, codeListColumn, codeLists, ReadCodeList),
                    Dictionary = ReadRelated(reader, dictionaryColumn, dictionaries, ReadDictionary),
                    DatasetEntity = ReadRelated(reader, datasetColumn, datasets, ReadDataset),
                    VariableEntity = ReadRelated(reader, variableColumn, variables, ReadVariable),
                    WhereClauses = []
                };
                valueLevels.Add(dto);
                byId.Add(dto.Id, dto);
            }
        }

        if (valueLevels.Count == 0)
            return valueLevels;

        // Read children separately so a level with many conditions does not repeat the full root row.
        // The WHERE variable has its code list populated, unlike the parent level's variable.
        var clauseVariables = new Dictionary<int, Variable>();
        var clauseCodeLists = new Dictionary<int, CodeList>();
        using var clauseReader = await ado.GetDataReaderAsync(clauseSql, parameters);
        var clauseVariableColumn = clauseReader.GetOrdinal("VariableRowId");
        var clauseCodeListColumn = clauseReader.GetOrdinal("CodeListRowId");
        while (clauseReader.Read())
        {
            var valueLevelId = clauseReader.GetInt32(1);
            if (!byId.TryGetValue(valueLevelId, out var level))
                continue;

            var variable = ReadRelated(clauseReader, clauseVariableColumn, clauseVariables, ReadVariable);
            if (variable != null)
                variable.CodeList = ReadRelated(clauseReader, clauseCodeListColumn, clauseCodeLists, ReadCodeList);

            level.WhereClauses!.Add(new WhereClauseDto
            {
                Id = clauseReader.GetInt32(0),
                ValueLevelId = valueLevelId,
                Variable = GetStringOrNull(clauseReader, 2),
                VariableId = GetInt32OrNull(clauseReader, 3) ?? 0,
                VariableEntity = variable,
                Comparator = GetStringOrNull(clauseReader, 4),
                Values = GetStringOrNull(clauseReader, 5)
            });
        }

        return valueLevels;
    }

    private static Dataset ReadDataset(IDataRecord row, int start, int id) => new()
    {
        Id = id,
        Name = GetStringOrNull(row, start + 1),
        Label = GetStringOrNull(row, start + 2),
        Class = GetStringOrNull(row, start + 3),
        SubClass = GetStringOrNull(row, start + 4),
        Structure = GetStringOrNull(row, start + 5),
        KeyVariables = GetStringOrNull(row, start + 6),
        Standard = GetStringOrNull(row, start + 7),
        HasNoData = GetStringOrNull(row, start + 8),
        Repeating = GetStringOrNull(row, start + 9),
        ReferenceData = GetStringOrNull(row, start + 10),
        CommentId = GetInt32OrNull(row, start + 11) ?? 0,
        CommentUniqueId = GetStringOrNull(row, start + 12),
        DeveloperNotes = GetStringOrNull(row, start + 13),
        Language = (Language)(GetInt32OrNull(row, start + 14) ?? 0),
        IsTemplate = GetBooleanOrDefault(row, start + 15),
        HasErrors = GetBooleanOrDefault(row, start + 16),
        ProjectId = GetInt32OrNull(row, start + 17) ?? 0,
        CdiscDataType = (CdiscDataType)(GetInt32OrNull(row, start + 18) ?? 0)
    };

    // Matches VariableColumns above. Navigation properties are loaded only when explicitly included.
    private static Variable ReadVariable(IDataRecord row, int start, int id) => new()
    {
        Id = id,
        ProjectId = GetInt32OrNull(row, start + 1) ?? 0,
        CdiscDataType = (CdiscDataType)(GetInt32OrNull(row, start + 2) ?? 0),
        DatasetId = GetInt32OrNull(row, start + 3) ?? 0,
        Order = GetInt32OrNull(row, start + 4) ?? 0,
        DatasetName = GetStringOrNull(row, start + 5),
        VariableName = GetStringOrNull(row, start + 6),
        Label = GetStringOrNull(row, start + 7),
        DataType = GetStringOrNull(row, start + 8),
        Length = GetInt32OrNull(row, start + 9),
        SignificantDigits = GetInt32OrNull(row, start + 10),
        Format = GetStringOrNull(row, start + 11),
        Mandatory = GetStringOrNull(row, start + 12),
        AssignedValue = GetStringOrNull(row, start + 13),
        CodeListId = GetInt32OrNull(row, start + 14) ?? 0,
        CodeListUniqueId = GetStringOrNull(row, start + 15),
        Common = GetStringOrNull(row, start + 16),
        Origin = GetStringOrNull(row, start + 17),
        Source = GetStringOrNull(row, start + 18),
        Pages = GetStringOrNull(row, start + 19),
        MethodId = GetInt32OrNull(row, start + 20) ?? 0,
        MethodUniqueId = GetStringOrNull(row, start + 21),
        DictionaryId = GetInt32OrNull(row, start + 22) ?? 0,
        DictionaryUniqueId = GetStringOrNull(row, start + 23),
        Predecessor = GetStringOrNull(row, start + 24),
        Role = GetStringOrNull(row, start + 25),
        HasNoData = GetStringOrNull(row, start + 26),
        CommentId = GetInt32OrNull(row, start + 27) ?? 0,
        CommentUniqueId = GetStringOrNull(row, start + 28),
        Core = GetStringOrNull(row, start + 29),
        DefaultCodeList = GetStringOrNull(row, start + 30),
        DeveloperNotes = GetStringOrNull(row, start + 31),
        HasErrors = GetBooleanOrDefault(row, start + 32)
    };

    public async Task<List<ValueLevelDto>> GetAllValueLevelDtosWithoutErrorAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var valueLevels = await sqlSugar.Queryable<ValueLevel>()
            .Includes(o => o.CodeList)
            .Includes(o => o.Dictionary)
            .Includes(o => o.Method)
            .Includes(o => o.Comment)
            .Includes(o => o.WhereClauses)
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && !x.HasErrors)
            .ToListAsync();
        return valueLevels.Select(static valueLevel => new ValueLevelDto
        {
            Id = valueLevel.Id,
            ProjectId = valueLevel.ProjectId,
            CdiscDataType = valueLevel.CdiscDataType,
            Order = valueLevel.Order,
            Dataset = valueLevel.Dataset,
            DatasetId = valueLevel.DatasetId,
            DatasetEntity = valueLevel.DatasetEntity,
            Variable = valueLevel.Variable,
            VariableId = valueLevel.VariableId,
            VariableEntity = valueLevel.VariableEntity,
            WhereClause = valueLevel.WhereClause,
            WhereClauses = valueLevel.WhereClauses is { } clauses
                ? new AvaloniaList<WhereClauseDto>(clauses.Select(static clause => new WhereClauseDto
                {
                    Id = clause.Id,
                    ValueLevelId = clause.ValueLevelId,
                    Variable = clause.Variable,
                    VariableId = clause.VariableId,
                    VariableEntity = clause.VariableEntity,
                    Comparator = clause.Comparator,
                    Values = clause.Values
                }))
                : null,
            Label = valueLevel.Label,
            Type = valueLevel.Type,
            Length = valueLevel.Length,
            Digits = valueLevel.Digits,
            Format = valueLevel.Format,
            Mandatory = valueLevel.Mandatory,
            CodeListId = valueLevel.CodeListId,
            CodeList = valueLevel.CodeList,
            CodeListUniqueId = valueLevel.CodeListUniqueId,
            DictionaryId = valueLevel.DictionaryId,
            Dictionary = valueLevel.Dictionary,
            DictionaryUniqueId = valueLevel.DictionaryUniqueId,
            Origin = valueLevel.Origin,
            Source = valueLevel.Source,
            Pages = valueLevel.Pages,
            MethodId = valueLevel.MethodId,
            Method = valueLevel.Method,
            MethodUniqueId = valueLevel.MethodUniqueId,
            Predecessor = valueLevel.Predecessor,
            CommentId = valueLevel.CommentId,
            Comment = valueLevel.Comment,
            CommentUniqueId = valueLevel.CommentUniqueId,
            DeveloperNotes = valueLevel.DeveloperNotes,
            HasErrors = valueLevel.HasErrors
        }).ToList();
    }

    public async Task<List<ValueLevel>> GetAllValueLevelsWithoutErrorAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<ValueLevel>()
            .Includes(o => o.CodeList)
            .Includes(o => o.Method)
            .Includes(o => o.Comment)
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && !x.HasErrors)
            .ToListAsync();
    }

    public async Task<int> DeleteValueLevelAsync(ValueLevelDto valueLevelDto)
    {
        return await DeleteValueLevelsAsync([valueLevelDto]);
    }

    public async Task<int> DeleteValueLevelsAsync(IReadOnlyList<ValueLevelDto> valueLevels)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var ids = ReferenceDeletionBatch.NormalizeIds(valueLevels
            .Where(valueLevel => valueLevel.CdiscDataType == dataType &&
                                 (valueLevel.ProjectId == 0 || valueLevel.ProjectId == projectId))
            .Select(valueLevel => valueLevel.Id));
        if (projectId <= 0 || ids.Count == 0)
            return 0;

        return await ReferenceDeletionBatch.ExecuteInProjectTransactionAsync(sqlSugar, async projectDb =>
        {
            var deleted = 0;
            foreach (var batch in ReferenceDeletionBatch.ChunkIds(ids))
            {
                var validIds = await projectDb.Queryable<ValueLevel>()
                    .Where(valueLevel => valueLevel.ProjectId == projectId &&
                                         valueLevel.CdiscDataType == dataType && batch.Contains(valueLevel.Id))
                    .Select(valueLevel => valueLevel.Id)
                    .ToListAsync();
                if (validIds.Count == 0)
                    continue;

                await projectDb.Deleteable<Issue>()
                    .Where(issue => issue.ProjectId == projectId && issue.CdiscDataType == dataType &&
                                    (issue.EntityType == nameof(ValueLevelDto) || issue.EntityType == nameof(ValueLevel)) &&
                                    validIds.Contains(issue.EntityId))
                    .ExecuteCommandAsync();
                foreach (var validBatch in ReferenceDeletionBatch.ChunkIds(validIds))
                    await projectDb.Deleteable<WhereClause>()
                        .Where(whereClause => validBatch.Contains(whereClause.ValueLevelId))
                        .ExecuteCommandAsync();
                deleted += await projectDb.Deleteable<ValueLevel>()
                    .Where(valueLevel => valueLevel.ProjectId == projectId &&
                                         valueLevel.CdiscDataType == dataType && validIds.Contains(valueLevel.Id))
                    .ExecuteCommandAsync();
            }
            return deleted;
        });
    }

    public async Task<int> UpdateValueLevelAsync(ValueLevelDto valueLevelDto)
    {
        return await sqlSugar.Updateable(valueLevelDto.ToEntity()).ExecuteCommandAsync();
    }

    public async Task<ValueLevelDto> InsertValueLevelAsync(ValueLevel valueLevel)
    {
        var entity = await sqlSugar.Insertable(valueLevel).ExecuteReturnEntityAsync();
        return entity.ToDto();
    }

    public async Task<ValueLevelDto> InsertValueLevelAsync(ValueLevelDto valueLevelDto)
    {
        var valueLevel = valueLevelDto.ToEntity();
        return await InsertValueLevelAsync(valueLevel);
    }

    public async Task<bool> SaveValueLevelsAsync(List<ValueLevelDto> valueLevels)
    {
        if (valueLevels.Count == 0)
            return false;

        var columns = new[]
        {
            "Order", "Dataset", "DatasetId", "Variable", "VariableId", "WhereClause", "Label", "Type",
            "Length", "Digits", "Format", "Mandatory", "CodeListId", "CodeListUniqueId", "DictionaryId",
            "DictionaryUniqueId", "Origin", "Source", "Pages", "MethodId", "MethodUniqueId", "Predecessor",
            "CommentId", "CommentUniqueId", "DeveloperNotes", "HasErrors"
        };
        var saved = await SqliteMetadataBatchSave.SaveAsync(
            sqlSugar, currentProjectService, "ValueLevel", valueLevels, columns,
            static row =>
            [
                row.Order, row.Dataset, row.DatasetId, row.Variable, row.VariableId, row.WhereClause, row.Label,
                row.Type, row.Length, row.Digits, row.Format, row.Mandatory, row.CodeListId, row.CodeListUniqueId,
                row.DictionaryId, row.DictionaryUniqueId, row.Origin, row.Source, row.Pages, row.MethodId,
                row.MethodUniqueId, row.Predecessor, row.CommentId, row.CommentUniqueId, row.DeveloperNotes,
                row.HasErrors
            ],
            saveClauses: true);

        return saved > 0;
    }

    public async Task<int> AssignMethodToValueLevelsAsync(int methodId, string methodUniqueId, IReadOnlyList<int> valueLevelIds)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var ids = valueLevelIds.Distinct().Where(id => id > 0).ToList();
        if (methodId == 0 || string.IsNullOrWhiteSpace(methodUniqueId) || projectId == 0 || ids.Count == 0)
            return 0;

        return await sqlSugar.Updateable<ValueLevel>()
            .SetColumns(valueLevel => new ValueLevel
            {
                MethodId = methodId,
                MethodUniqueId = methodUniqueId
            })
            .Where(valueLevel => ids.Contains(valueLevel.Id) &&
                                 valueLevel.ProjectId == projectId &&
                                 valueLevel.CdiscDataType == dataType &&
                                 valueLevel.MethodId == 0)
            .ExecuteCommandAsync();
    }

    public async Task<int> AssignCommentToValueLevelsAsync(int commentId, string commentUniqueId, IReadOnlyList<int> valueLevelIds)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var ids = valueLevelIds.Distinct().Where(id => id > 0).ToList();
        if (commentId == 0 || string.IsNullOrWhiteSpace(commentUniqueId) || projectId == 0 || ids.Count == 0)
            return 0;

        return await sqlSugar.Updateable<ValueLevel>()
            .SetColumns(valueLevel => new ValueLevel
            {
                CommentId = commentId,
                CommentUniqueId = commentUniqueId
            })
            .Where(valueLevel => ids.Contains(valueLevel.Id) &&
                                 valueLevel.ProjectId == projectId &&
                                 valueLevel.CdiscDataType == dataType &&
                                 valueLevel.CommentId == 0)
            .ExecuteCommandAsync();
    }
}

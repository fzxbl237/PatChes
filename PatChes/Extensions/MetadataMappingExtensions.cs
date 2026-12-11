using System.Collections.Generic;
using System.Linq;
using Avalonia.Collections;
using PatChes.Models;
using PatChes.Models.Dto;

namespace PatChes.Extensions;

// Keep the entity/DTO boundary statically typed for NativeAOT.
internal static partial class MetadataMappingExtensions
{
    public static Project ToEntity(this ProjectDto source) => new()
    {
        Id = source.Id,
        ProjectCode = source.ProjectCode,
        ProtocolCode = source.ProtocolCode,
        ProtocolDescription = source.ProtocolDescription,
        DrugCode = source.DrugCode,
        HasErrors = source.HasErrors
    };

    public static ProjectDto ToDto(this Project source) => new()
    {
        Id = source.Id,
        ProjectId = source.Id,
        ProjectCode = source.ProjectCode,
        ProtocolCode = source.ProtocolCode,
        ProtocolDescription = source.ProtocolDescription,
        DrugCode = source.DrugCode,
        HasErrors = source.HasErrors
    };

    public static Dataset ToEntity(this DatasetDto source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        Name = source.Name,
        Label = source.Label,
        Class = source.Class,
        SubClass = source.SubClass,
        Structure = source.Structure,
        KeyVariables = source.KeyVariables,
        Standard = source.Standard,
        HasNoData = source.HasNoData,
        Repeating = source.Repeating,
        ReferenceData = source.ReferenceData,
        CommentId = source.CommentId,
        Comment = CopyComment(source.Comment),
        CommentUniqueId = source.CommentUniqueId,
        DeveloperNotes = source.DeveloperNotes,
        Language = source.Language,
        IsTemplate = source.IsTemplate,
        HasErrors = source.HasErrors
    };

    public static DatasetDto ToDto(this Dataset source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        Name = source.Name,
        Label = source.Label,
        Class = source.Class,
        SubClass = source.SubClass,
        Structure = source.Structure,
        KeyVariables = source.KeyVariables,
        Standard = source.Standard,
        HasNoData = source.HasNoData,
        Repeating = source.Repeating,
        ReferenceData = source.ReferenceData,
        CommentId = source.CommentId,
        Comment = CopyComment(source.Comment),
        CommentUniqueId = source.CommentUniqueId,
        DeveloperNotes = source.DeveloperNotes,
        Language = source.Language,
        IsTemplate = source.IsTemplate,
        HasErrors = source.HasErrors
    };

    public static Document ToEntity(this DocumentDto source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        UniqueId = source.UniqueId,
        Title = source.Title,
        Href = source.Href,
        HasErrors = source.HasErrors,
        IsUniqueIdDuplicate = source.IsUniqueIdDuplicate,
        IsTitleDuplicate = source.IsTitleDuplicate,
        IsHrefDuplicate = source.IsHrefDuplicate
    };

    public static DocumentDto ToDto(this Document source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        UniqueId = source.UniqueId,
        Title = source.Title,
        Href = source.Href,
        HasErrors = source.HasErrors,
        IsUniqueIdDuplicate = source.IsUniqueIdDuplicate,
        IsTitleDuplicate = source.IsTitleDuplicate,
        IsHrefDuplicate = source.IsHrefDuplicate
    };

    public static Comment ToEntity(this CommentDto source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        UniqueId = source.UniqueId,
        Description = source.Description,
        DocumentId = source.DocumentId,
        Document = CopyDocument(source.Document)!,
        DocumentUniqueId = source.DocumentUniqueId,
        Pages = source.Pages,
        HasErrors = source.HasErrors
    };

    public static CommentDto ToDto(this Comment source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        UniqueId = source.UniqueId,
        Description = source.Description,
        DocumentId = source.DocumentId,
        Document = CopyDocument(source.Document),
        DocumentUniqueId = source.DocumentUniqueId,
        Pages = source.Pages,
        HasErrors = source.HasErrors
    };

    public static Dictionary ToEntity(this DictionaryDto source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        UniqueId = source.UniqueId,
        Name = source.Name,
        DataType = source.DataType,
        DictionaryName = source.DictionaryName,
        Version = source.Version,
        HasErrors = source.HasErrors
    };

    public static DictionaryDto ToDto(this Dictionary source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        UniqueId = source.UniqueId,
        Name = source.Name,
        DataType = source.DataType,
        DictionaryName = source.DictionaryName,
        Version = source.Version,
        HasErrors = source.HasErrors
    };

    public static Method ToEntity(this MethodDto source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        UniqueId = source.UniqueId,
        Name = source.Name,
        Type = source.Type,
        Description = source.Description,
        ExpressionContext = source.ExpressionContext,
        ExpressionCode = source.ExpressionCode,
        Pages = source.Pages,
        DocumentId = source.DocumentId,
        Document = CopyDocument(source.Document),
        DocumentUniqueId = source.DocumentUniqueId,
        HasErrors = source.HasErrors,
        IsUniqueIdDuplicate = source.IsUniqueIdDuplicate,
        HasNameDuplicate = source.HasNameDuplicate
    };

    public static MethodDto ToDto(this Method source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        UniqueId = source.UniqueId,
        Name = source.Name,
        Type = source.Type,
        Description = source.Description,
        ExpressionContext = source.ExpressionContext,
        ExpressionCode = source.ExpressionCode,
        Pages = source.Pages,
        DocumentId = source.DocumentId,
        Document = CopyDocument(source.Document),
        DocumentUniqueId = source.DocumentUniqueId,
        HasErrors = source.HasErrors,
        IsUniqueIdDuplicate = source.IsUniqueIdDuplicate,
        HasNameDuplicate = source.HasNameDuplicate
    };

    public static CodeList ToEntity(this CodeListDto source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        UniqueId = source.UniqueId,
        CodeListRef = source.CodeListRef,
        Name = source.Name,
        Code = source.Code,
        Type = source.Type,
        Terminology = source.Terminology,
        CommentId = source.CommentId,
        Comment = CopyComment(source.Comment),
        CommentUniqueId = source.CommentUniqueId,
        DeveloperNotes = source.DeveloperNotes,
        HasErrors = source.HasErrors,
        Terms = CopyTerms(source.Terms)
    };

    public static CodeListDto ToDto(this CodeList source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        UniqueId = source.UniqueId,
        CodeListRef = source.CodeListRef,
        Name = source.Name,
        Code = source.Code,
        Type = source.Type,
        Terminology = source.Terminology,
        CommentId = source.CommentId,
        Comment = CopyComment(source.Comment),
        CommentUniqueId = source.CommentUniqueId,
        DeveloperNotes = source.DeveloperNotes,
        HasErrors = source.HasErrors,
        Terms = CopyTerms(source.Terms)
    };

    public static Term ToEntity(this TermDto source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        Name = source.Name,
        CommentId = source.CommentId,
        Comment = CopyComment(source.Comment),
        CommentUniqueId = source.CommentUniqueId,
        CodeListId = source.CodeListId,
        CodeList = CopyCodeList(source.CodeList),
        CodeListUniqueId = source.CodeListUniqueId,
        Order = source.Order,
        Code = source.Code,
        DecodedValue = source.DecodedValue,
        HasErrors = source.HasErrors,
        IsNameDuplicate = source.IsNameDuplicate,
        DecodedValueConsistent = source.DecodedValueConsistent
    };

    public static TermDto ToDto(this Term source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        Name = source.Name,
        CommentId = source.CommentId,
        Comment = CopyComment(source.Comment),
        CommentUniqueId = source.CommentUniqueId,
        CodeListId = source.CodeListId,
        CodeList = CopyCodeList(source.CodeList),
        CodeListUniqueId = source.CodeListUniqueId,
        Order = source.Order,
        Code = source.Code,
        DecodedValue = source.DecodedValue,
        HasErrors = source.HasErrors,
        IsNameDuplicate = source.IsNameDuplicate,
        DecodedValueConsistent = source.DecodedValueConsistent
    };

    public static Variable ToEntity(this VariableDto source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        Order = source.Order,
        DatasetId = source.DatasetId,
        DatasetName = source.DatasetName,
        VariableName = source.VariableName,
        Label = source.Label,
        DataType = source.DataType,
        Length = source.Length,
        SignificantDigits = source.SignificantDigits,
        Format = source.Format,
        Mandatory = source.Mandatory,
        AssignedValue = source.AssignedValue,
        CodeListId = source.CodeListId,
        CodeList = CopyCodeList(source.CodeList),
        CodeListUniqueId = source.CodeListUniqueId,
        Common = source.Common,
        Origin = source.Origin,
        Source = source.Source,
        Pages = source.Pages,
        MethodId = source.MethodId,
        Method = CopyMethod(source.Method),
        MethodUniqueId = source.MethodUniqueId,
        DictionaryId = source.DictionaryId,
        Dictionary = CopyDictionary(source.Dictionary),
        DictionaryUniqueId = source.DictionaryUniqueId,
        Predecessor = source.Predecessor,
        Role = source.Role,
        HasNoData = source.HasNoData,
        CommentId = source.CommentId,
        Comment = CopyComment(source.Comment),
        CommentUniqueId = source.CommentUniqueId,
        Core = source.Core,
        DefaultCodeList = source.DefaultCodeList,
        DeveloperNotes = source.DeveloperNotes,
        HasErrors = source.HasErrors
    };

    public static VariableDto ToDto(this Variable source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        Order = source.Order,
        DatasetId = source.DatasetId,
        DatasetName = source.DatasetName,
        VariableName = source.VariableName,
        Label = source.Label,
        DataType = source.DataType,
        Length = source.Length,
        SignificantDigits = source.SignificantDigits,
        Format = source.Format,
        Mandatory = source.Mandatory,
        AssignedValue = source.AssignedValue,
        CodeListId = source.CodeListId,
        CodeList = CopyCodeList(source.CodeList),
        CodeListUniqueId = source.CodeListUniqueId,
        Common = source.Common,
        Origin = source.Origin,
        Source = source.Source,
        Pages = source.Pages,
        MethodId = source.MethodId,
        Method = CopyMethod(source.Method),
        MethodUniqueId = source.MethodUniqueId,
        DictionaryId = source.DictionaryId,
        Dictionary = CopyDictionary(source.Dictionary),
        DictionaryUniqueId = source.DictionaryUniqueId,
        Predecessor = source.Predecessor,
        Role = source.Role,
        HasNoData = source.HasNoData,
        CommentId = source.CommentId,
        Comment = CopyComment(source.Comment),
        CommentUniqueId = source.CommentUniqueId,
        IsPremVariable = source.IsPremVariable,
        Core = source.Core,
        DefaultCodeList = source.DefaultCodeList,
        DeveloperNotes = source.DeveloperNotes,
        HasErrors = source.HasErrors
    };

    public static ValueLevel ToEntity(this ValueLevelDto source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        Order = source.Order,
        Dataset = source.Dataset,
        DatasetId = source.DatasetId,
        DatasetEntity = source.DatasetEntity?.CopyTemplate(),
        Variable = source.Variable,
        VariableId = source.VariableId,
        VariableEntity = source.VariableEntity is { } variable ? CopyVariable(variable) : null,
        WhereClauses = source.WhereClauses?.Select(static clause => clause.ToEntity()).ToList(),
        WhereClause = source.WhereClause,
        Label = source.Label,
        Type = source.Type,
        Length = source.Length,
        Digits = source.Digits,
        Format = source.Format,
        Mandatory = source.Mandatory,
        CodeListId = source.CodeListId,
        CodeList = CopyCodeList(source.CodeList),
        CodeListUniqueId = source.CodeListUniqueId,
        DictionaryId = source.DictionaryId,
        Dictionary = CopyDictionary(source.Dictionary),
        DictionaryUniqueId = source.DictionaryUniqueId,
        Origin = source.Origin,
        Source = source.Source,
        Pages = source.Pages,
        MethodId = source.MethodId,
        Method = CopyMethod(source.Method),
        MethodUniqueId = source.MethodUniqueId,
        Predecessor = source.Predecessor,
        CommentId = source.CommentId,
        Comment = CopyComment(source.Comment),
        CommentUniqueId = source.CommentUniqueId,
        DeveloperNotes = source.DeveloperNotes,
        HasErrors = source.HasErrors
    };

    public static ValueLevelDto ToDto(this ValueLevel source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        Order = source.Order,
        Dataset = source.Dataset,
        DatasetId = source.DatasetId,
        DatasetEntity = source.DatasetEntity?.CopyTemplate(),
        Variable = source.Variable,
        VariableId = source.VariableId,
        VariableEntity = source.VariableEntity is { } variable ? CopyVariable(variable) : null,
        WhereClauses = source.WhereClauses is { } clauses
            ? new AvaloniaList<WhereClauseDto>(clauses.Select(static clause => clause.ToDto()))
            : null,
        WhereClause = source.WhereClause,
        Label = source.Label,
        Type = source.Type,
        Length = source.Length,
        Digits = source.Digits,
        Format = source.Format,
        Mandatory = source.Mandatory,
        CodeListId = source.CodeListId,
        CodeList = CopyCodeList(source.CodeList),
        CodeListUniqueId = source.CodeListUniqueId,
        DictionaryId = source.DictionaryId,
        Dictionary = CopyDictionary(source.Dictionary),
        DictionaryUniqueId = source.DictionaryUniqueId,
        Origin = source.Origin,
        Source = source.Source,
        Pages = source.Pages,
        MethodId = source.MethodId,
        Method = CopyMethod(source.Method),
        MethodUniqueId = source.MethodUniqueId,
        Predecessor = source.Predecessor,
        CommentId = source.CommentId,
        Comment = CopyComment(source.Comment),
        CommentUniqueId = source.CommentUniqueId,
        DeveloperNotes = source.DeveloperNotes,
        HasErrors = source.HasErrors
    };

    private static WhereClause ToEntity(this WhereClauseDto source) => new()
    {
        Id = source.Id,
        ValueLevelId = source.ValueLevelId,
        Variable = source.Variable,
        VariableEntity = source.VariableEntity is { } variable ? CopyVariable(variable) : null,
        VariableId = source.VariableId,
        Comparator = source.Comparator,
        Values = source.Values
    };

    private static WhereClauseDto ToDto(this WhereClause source) => new()
    {
        Id = source.Id,
        ValueLevelId = source.ValueLevelId,
        Variable = source.Variable,
        VariableEntity = source.VariableEntity is { } variable ? CopyVariable(variable) : null,
        VariableId = source.VariableId,
        Comparator = source.Comparator,
        Values = source.Values
    };
}

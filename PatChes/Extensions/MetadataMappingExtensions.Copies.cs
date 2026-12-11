using System.Collections.Generic;
using System.Linq;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Settings;

namespace PatChes.Extensions;

internal static partial class MetadataMappingExtensions
{
    public static Dataset CopyTemplate(this DatasetTemplate source) => new()
    {
        Id = source.Id,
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
        Language = source.Language,
        CdiscDataType = source.CdiscDataType,
        Variables = source.Variables?.Select(static variable => new Variable
        {
            Id = variable.Id,
            Order = variable.Order,
            DatasetName = variable.DatasetName,
            VariableName = variable.VariableName,
            Label = variable.Label,
            DataType = variable.DataType,
            Mandatory = variable.Mandatory,
            Role = variable.Role,
            Core = variable.Core,
            CdiscDataType = variable.CdiscDataType,
            DatasetId = variable.DatasetId
        }).ToList()
    };

    public static Dataset CopyTemplate(this Dataset source) => new()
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
        HasErrors = source.HasErrors,
        Variables = source.Variables?.Select(CopyVariable).ToList()
    };

    public static ProjectDto CopyForEdit(this ProjectDto source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        IsSelected = source.IsSelected,
        HasChanged = source.HasChanged,
        HasErrors = source.HasErrors,
        Errors = source.Errors.ToDictionary(entry => entry.Key, entry => entry.Value.ToList()),
        ProjectCode = source.ProjectCode,
        ProtocolCode = source.ProtocolCode,
        ProtocolDescription = source.ProtocolDescription,
        DrugCode = source.DrugCode
    };

    public static CodeListDto CopyForEdit(this CodeListDto source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        IsSelected = source.IsSelected,
        HasChanged = source.HasChanged,
        HasErrors = source.HasErrors,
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
        Terms = CopyTerms(source.Terms),
        IsUniqueIdDuplicate = source.IsUniqueIdDuplicate,
        IsNameDuplicate = source.IsNameDuplicate,
        CommentExist = source.CommentExist,
        IsReferenced = source.IsReferenced
    };

    public static CommentDto CopyForEdit(this CommentDto source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        IsSelected = source.IsSelected,
        HasChanged = source.HasChanged,
        HasErrors = source.HasErrors,
        UniqueId = source.UniqueId,
        Description = source.Description,
        DocumentId = source.DocumentId,
        Document = CopyDocument(source.Document),
        DocumentUniqueId = source.DocumentUniqueId,
        Pages = source.Pages,
        IsUniqueIdDuplicate = source.IsUniqueIdDuplicate,
        IsDescriptionDuplicate = source.IsDescriptionDuplicate,
        IsReferenced = source.IsReferenced
    };

    public static MethodDto CopyForEdit(this MethodDto source) => new()
    {
        Id = source.Id,
        ProjectId = source.ProjectId,
        CdiscDataType = source.CdiscDataType,
        IsSelected = source.IsSelected,
        HasChanged = source.HasChanged,
        HasErrors = source.HasErrors,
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
        IsUniqueIdDuplicate = source.IsUniqueIdDuplicate,
        HasNameDuplicate = source.HasNameDuplicate,
        IsReferenced = source.IsReferenced
    };

    private static Document? CopyDocument(Document? source) => source is null ? null : new()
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

    private static Comment? CopyComment(Comment? source) => source is null ? null : new()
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

    private static Dictionary? CopyDictionary(Dictionary? source) => source is null ? null : new()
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

    private static Method? CopyMethod(Method? source) => source is null ? null : new()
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

    private static CodeList? CopyCodeList(CodeList? source, Dictionary<CodeList, CodeList>? copies = null)
    {
        if (source is null)
            return null;
        if (copies is not null && copies.TryGetValue(source, out var existing))
            return existing;

        var copy = new CodeList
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
            HasErrors = source.HasErrors
        };

        // Terms can point back to their owning CodeList. Register the clone before descending.
        copies ??= source.Terms is null ? null : new(ReferenceEqualityComparer.Instance);
        copies?.Add(source, copy);
        copy.Terms = CopyTerms(source.Terms, copies);
        return copy;
    }

    private static List<Term>? CopyTerms(List<Term>? source, Dictionary<CodeList, CodeList>? copies = null)
    {
        if (source is null)
            return null;

        var result = new List<Term>(source.Count);
        foreach (var term in source)
        {
            if (term.CodeList is not null)
                copies ??= new(ReferenceEqualityComparer.Instance);

            result.Add(new Term
            {
                Id = term.Id,
                ProjectId = term.ProjectId,
                CdiscDataType = term.CdiscDataType,
                Name = term.Name,
                CommentId = term.CommentId,
                Comment = CopyComment(term.Comment),
                CommentUniqueId = term.CommentUniqueId,
                CodeListId = term.CodeListId,
                CodeList = CopyCodeList(term.CodeList, copies),
                CodeListUniqueId = term.CodeListUniqueId,
                Order = term.Order,
                Code = term.Code,
                DecodedValue = term.DecodedValue,
                HasErrors = term.HasErrors,
                IsNameDuplicate = term.IsNameDuplicate,
                DecodedValueConsistent = term.DecodedValueConsistent
            });
        }

        return result;
    }

    private static Variable CopyVariable(Variable source) => new()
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
}

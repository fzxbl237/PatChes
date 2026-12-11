using Avalonia.Collections;
using PatChes.Controls.DataGrid;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;

namespace PatChes.Xpt.Tests;

public sealed class MetadataMappingTests
{
    [Fact]
    public void ProjectMappingPreservesFieldsUsedWhenCreatingAProject()
    {
        var dto = new ProjectDto
        {
            ProjectCode = "AOT-SMOKE",
            ProtocolCode = "PROTO-1",
            ProtocolDescription = "AOT project creation",
            DrugCode = "DRUG-1"
        };

        var entity = dto.ToEntity();
        var mappedDto = entity.ToDto();

        Assert.Equal(dto.ProjectCode, entity.ProjectCode);
        Assert.Equal(dto.ProtocolCode, entity.ProtocolCode);
        Assert.Equal(dto.ProtocolDescription, entity.ProtocolDescription);
        Assert.Equal(dto.DrugCode, entity.DrugCode);
        Assert.Equal(entity.Id, mappedDto.ProjectId);
        Assert.Equal(dto.ProjectCode, mappedDto.ProjectCode);
    }

    [Fact]
    public void ProjectEditCopyKeepsSavedRowUnchangedUntilConfirmation()
    {
        var original = new ProjectDto { Id = 7, ProjectId = 7, ProtocolCode = "ORIGINAL" };
        var draft = original.CopyForEdit();
        draft.ProtocolCode = "EDITED";

        Assert.Equal(original.Id, draft.Id);
        Assert.Equal(original.ProjectId, draft.ProjectId);
        Assert.Equal("ORIGINAL", original.ProtocolCode);
        Assert.Equal("EDITED", draft.ToEntity().ProtocolCode);
    }

    [Fact]
    public void ValueLevelMappingCopiesWhereClausesBetweenCollectionTypes()
    {
        var dto = new ValueLevelDto
        {
            Id = 7,
            ProjectId = 3,
            WhereClauses = new AvaloniaList<WhereClauseDto>
            {
                new()
                {
                    Id = 11,
                    ValueLevelId = 7,
                    Variable = "LBTESTCD",
                    VariableId = 19,
                    Comparator = "EQ",
                    Values = "ALT"
                }
            }
        };

        var entity = dto.ToEntity();
        var mappedDto = entity.ToDto();

        var entityClause = Assert.Single(entity.WhereClauses!);
        var dtoClause = Assert.Single(mappedDto.WhereClauses!);
        Assert.Equal("LBTESTCD", entityClause.Variable);
        Assert.Equal("EQ", entityClause.Comparator);
        Assert.Equal("ALT", entityClause.Values);
        Assert.Equal("ALT", dtoClause.Values);
        Assert.NotSame(dto.WhereClauses![0], dtoClause);
    }

    [Fact]
    public void CopyingCodeListForEditExcludesValidationErrorsAndClonesTerms()
    {
        var source = new CodeListDto
        {
            Id = 4,
            ProjectId = 3,
            UniqueId = "CL.TEST",
            Name = "Test list",
            IsSelected = true,
            IsReferenced = true,
            Terms =
            [
                new Term
                {
                    Id = 9,
                    CodeListId = 4,
                    Name = "A",
                    Code = "A"
                }
            ]
        };
        source.SetErrorDictionary(new Dictionary<string, List<DataGridValidationResult>>
        {
            [nameof(CodeListDto.Name)] = [new("Invalid name", DataGridValidationSeverity.Error)]
        });

        var copy = source.CopyForEdit();

        Assert.NotSame(source, copy);
        Assert.NotSame(source.Terms, copy.Terms);
        Assert.NotSame(source.Terms![0], copy.Terms![0]);
        Assert.Equal(source.Terms[0].Name, copy.Terms[0].Name);
        Assert.Equal(source.IsSelected, copy.IsSelected);
        Assert.Equal(source.IsReferenced, copy.IsReferenced);
        Assert.Empty(copy.Errors);
        Assert.Single(source.Errors);
    }
}

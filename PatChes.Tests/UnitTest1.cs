using Net.Pinnacle21.Define.Parser;
using PatChes.Models;
using PatChes.Models.Dto;

namespace PatChes.Tests;

public class VariableTests
{
    [Fact]
    public void IsPremVariable_IsFalseWhenCoreIsNull()
    {
        var variable = new Variable { Core = null };

        Assert.False(variable.IsPremVariable);
    }

    [Theory]
    [InlineData("Required")]
    [InlineData("required")]
    [InlineData("EXPECTED")]
    [InlineData("Permissible")]
    public void IsPremVariable_IsCaseInsensitive(string core)
    {
        var variable = new Variable { Core = core };

        Assert.True(variable.IsPremVariable);
    }

    [Fact]
    public void IsPremVariable_IsFalseForOtherCore()
    {
        var variable = new Variable { Core = "Conditional" };

        Assert.False(variable.IsPremVariable);
    }
}

public class WhereClauseParserTests
{
    private readonly WhereClauseParser _parser = new();

    [Fact]
    public void Parse_ReadsAndConjunction()
    {
        var result = _parser.Parse("A = 1 AND B EQ 'two'");

        var conjunction = Assert.Single(result.Conjunctions);
        Assert.Equal(2, conjunction.Comparisons.Count);
        Assert.Equal("A", conjunction.Comparisons.First().Identifier);
        Assert.Equal(Comparator.EqualTo, conjunction.Comparisons.First().Comparator);
        Assert.Equal("1", conjunction.Comparisons.First().Values.Single());
        Assert.Equal("two", conjunction.Comparisons.Last().Values.Single());
    }

    [Fact]
    public void Parse_ReadsTopLevelOrWithAndBranches()
    {
        var result = _parser.Parse("A = 1 AND B = 2 OR C = 3");

        Assert.Equal(2, result.Conjunctions.Count);
        Assert.Equal(2, result.Conjunctions.First().Comparisons.Count);
        Assert.Equal("C", result.Conjunctions.Last().Comparisons.Single().Identifier);
    }

    [Fact]
    public void Parse_DoesNotSplitOrInsideQuotesOrListParentheses()
    {
        var result = _parser.Parse("A IN ('OR', 'x') OR B = 2");

        Assert.Equal(2, result.Conjunctions.Count);
        Assert.Equal(new[] { "OR", "x" }, result.Conjunctions.First().Comparisons.Single().Values);
        Assert.Equal("B", result.Conjunctions.Last().Comparisons.Single().Identifier);
    }
}

public class ValueLevelDtoTests
{
    [Fact]
    public void CacheKey_IsIndependentFromDatabaseId()
    {
        var dto = new ValueLevelDto { Id = 42, CacheKey = 42 };

        Assert.Equal(42, dto.CacheKey);
        dto.Id = 99;
        Assert.Equal(42, dto.CacheKey);
    }

    [Fact]
    public void ValueLevelDto_TracksWhereClausePresence()
    {
        var dto = new ValueLevelDto { WhereClause = "A = 1" };

        Assert.True(dto.WhereClauseExist);
        dto.WhereClause = null;
        Assert.False(dto.WhereClauseExist);
    }
}

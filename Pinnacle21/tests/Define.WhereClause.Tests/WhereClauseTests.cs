using Pinnacle21.Define.Evaluator;
using Pinnacle21.Define.Evaluator.Arm;
using Pinnacle21.Define.Models;
using Pinnacle21.Define.Models.Arm;
using Pinnacle21.Define.Parser;

namespace Pinnacle21.Define.WhereClause.Tests;

public class WhereClauseTests
{
    [Fact]
    public void ParsesAndOrInAndSymbols()
    {
        var parsed = new WhereClauseParser().Parse("""WHERE AGE GE 18 AND SEX IN ("M", "F, X") OR ARM = "A" && FLAG != N""");
        var groups = parsed.Conjunctions.ToList();
        Assert.Equal(2, groups.Count);
        var first = groups[0].Comparisons.ToList();
        Assert.Equal("AGE", first[0].Identifier);
        Assert.Equal(Comparator.GreaterThanEqualTo, first[0].Comparator);
        Assert.Equal("18", Assert.Single(first[0].Values));
        Assert.Equal(Comparator.In, first[1].Comparator);
        Assert.Equal(["M", "F, X"], first[1].Values);
        Assert.Equal("AGE GE 18 AND SEX IN (M, \"F, X\")", groups[0].ToString());
        var second = groups[1].Comparisons.ToList();
        Assert.Equal(Comparator.EqualTo, second[0].Comparator);
        Assert.Equal("A", Assert.Single(second[0].Values));
        Assert.Equal(Comparator.NotEqualTo, second[1].Comparator);
    }

    [Fact]
    public void RejectsEmptyAndReportsPosition()
    {
        var error = Assert.Throws<SyntaxException>(() => new WhereClauseParser().Parse("   "));
        Assert.Equal("Syntax error: The where clause was empty.", error.Message);
        Assert.Equal(0, error.Position);
        Assert.Null(new WhereClauseParser().TryParse("AGE"));
    }

    [Fact]
    public void HonorsDisabledOrAndNullChecks()
    {
        var strict = WhereClauseParserOptions.CreateBuilder().SetOrAllowed(false).SetNullChecksAllowed(true).Build();
        var parser = new WhereClauseParser(strict);
        var absorbed = Assert.Single(Assert.Single(parser.Parse("A EQ 1 OR B EQ 2").Conjunctions).Comparisons);
        Assert.Equal("1 OR B EQ 2", Assert.Single(absorbed.Values));
        var parsed = parser.Parse("VISIT IS NOT NULL AND FLAG IS NULL");
        var checks = Assert.Single(parsed.Conjunctions).Comparisons.ToList();
        Assert.Equal(Comparator.IsNotNull, checks[0].Comparator);
        Assert.Empty(checks[0].Values);
        Assert.Equal(Comparator.IsNull, checks[1].Comparator);
    }

    [Fact]
    public void KeepsComplexNames()
    {
        var options = WhereClauseParserOptions.CreateBuilder().SetComplexNamesAllowed(true).Build();
        var comparison = Assert.Single(Assert.Single(new WhereClauseParser(options).Parse("A B EQ 1").Conjunctions).Comparisons);
        Assert.Equal("A B", comparison.Identifier);
    }

    [Fact]
    public void ParsesPredecessorAndAnalysisCriteria()
    {
        var predecessor = PredecessorParser.Create().Parse("DM.USUBJID WHERE ARMCD eq 'A''B' AND FLAG = Y");
        Assert.NotNull(predecessor);
        Assert.Equal("DM", predecessor.DatasetName);
        Assert.Equal("USUBJID", predecessor.VariableName);
        Assert.Equal("A'B", predecessor.Conditions.First().Value);
        Assert.Equal("DM.USUBJID WHERE ARMCD = 'A''B' AND FLAG = 'Y'", predecessor.AsText());
        Assert.Null(PredecessorParser.Create().Parse("not a predecessor"));

        var criteria = new AnalysisCriteriaParser().Parse("ADSL[SAFFL EQ Y] ADAE[AESER EQ Y AND AESEV IN (MILD, MODERATE)]");
        Assert.Equal(["ADSL", "ADAE"], criteria.Select(item => item.Dataset));
        Assert.Equal("ADAE[AESER EQ Y AND AESEV IN (MILD, MODERATE)]", criteria.Last().ToString());
        Assert.Empty(new AnalysisCriteriaParser().TryParse("not["));
    }

    [Fact]
    public void EvaluatesWhereClauseAndSelectionCriteria()
    {
        var where = new WhereClauseEvaluator().Parse("LBTEST EQ ALT AND LBSTRESN GT 40");
        Assert.True(where.IsValid);
        Assert.Equal(["LBTEST", "LBSTRESN"], where.RangeChecks!.Select(check => check.Variable));
        Assert.Equal("GT", where.RangeChecks![1].Comparator);
        var absorbedOr = new WhereClauseEvaluator().Parse("A EQ 1 OR B EQ 2");
        Assert.True(absorbedOr.IsValid);
        Assert.Equal("1 OR B EQ 2", Assert.Single(Assert.Single(absorbedOr.RangeChecks!).Values!));
        Assert.False(new WhereClauseEvaluator().Parse("").IsValid);

        var selection = new SelectionCriteriaEvaluator().Parse("ADSL [SAFFL EQ Y]");
        Assert.True(selection.IsValid);
        Assert.Equal("ADSL", Assert.Single(selection.SelectionCriterionList!).Dataset);
        Assert.False(new SelectionCriteriaEvaluator().Parse("ADSL SAFFL EQ Y").IsValid);
    }

    [Fact]
    public void ValueCleanupUsesJavaTrimWithoutRemovingUnicodeSpacing()
    {
        Assert.Equal("\u2003Y\u2003", Assert.Single(EvaluatedRangeCheck.TryParseValue("EQ", "\u2003Y\u2003", true)));
        Assert.Equal("Y", Assert.Single(EvaluatedRangeCheck.TryParseValue("EQ", "\u0001Y\u0001", true)));
        Assert.Equal(new[] { "\u2003Y\u2003", "Z" }, EvaluatedRangeCheck.TrySplitParseValue("(\u2003Y\u2003,Z)", true));
        var comparison = DefaultComparison.CreateBuilder("A", Comparator.EqualTo, "\u2003Y\u2003").Build();
        Assert.Equal("\u2003Y\u2003", Assert.Single(WhereClauseEvaluator.GetEvaluatedRangeCheck(comparison).Values!));
        var nested = Assert.Single(Assert.Single(new WhereClauseParser().Parse("A IN ((B), C)").Conjunctions).Comparisons);
        Assert.Equal(new[] { "(B)", "C" }, nested.Values);
        Assert.Throws<SyntaxException>(() => new WhereClauseParser().Parse("A IN (B, C"));
    }

    [Fact]
    public void ComparatorParsingUsesDefaultCultureWithoutTrimmingLiterals()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
            Assert.Null(ComparatorLiteral.Parse("in"));
            Assert.Null(ComparatorLiteral.Parse("notin"));
            Assert.Null(ComparatorLiteral.Parse("is null"));
            Assert.Equal(Comparator.In, ComparatorLiteral.Parse("IN"));
            Assert.Equal(Comparator.In, ComparatorLiteral.Parse("\u0131N"));
            Assert.Null(ComparatorLiteral.Parse("\u0130N"));
            Assert.Equal(Comparator.EqualTo, ComparatorLiteral.Parse("eq"));
            Assert.Null(ComparatorLiteral.Parse(" EQ "));
            Assert.Null(ComparatorLiteral.Parse(null));
            Assert.True(EvaluatedRangeCheck.IsMultiValueComparator("\u0131N"));
            Assert.True(EvaluatedRangeCheck.IsMultiValueComparator("\u0130N"));
            Assert.False(EvaluatedRangeCheck.IsMultiValueComparator("\u0131R"));
            Assert.Equal(Comparator.In, Assert.Single(Assert.Single(new WhereClauseParser().Parse("FLAG in (Y,N)").Conjunctions).Comparisons).Comparator);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void ComparisonBuildersValidateNullOperatorsAfterIdentifiers()
    {
        var builder = DefaultComparison.CreateBuilder().SetComparator(null).AddValue("Y");
        Assert.Equal("A where clause identifier cannot be blank.", Assert.Throws<InvalidOperationException>(builder.Build).Message);
        builder.SetIdentifier("FLAG");
        Assert.Equal("A where clause must specify a comparison operator", Assert.Throws<InvalidOperationException>(builder.Build).Message);
        Assert.Equal("A where clause must specify a comparison operator", Assert.Throws<InvalidOperationException>(() => DefaultComparison.CreateBuilder("FLAG", null, "Y").Build()).Message);
        builder.SetComparator(Comparator.EqualTo);
        Assert.Equal("FLAG EQ Y", builder.Build().ToString());
        Assert.Equal(Comparator.EqualTo, DefaultComparison.CreateBuilder().SetIdentifier("FLAG").AddValue("Y").Build().Comparator);
    }

    [Fact]
    public void RangeCheckFallbacksAreReadOnlyButSuccessfulValuesRemainMutable()
    {
        var fallback = EvaluatedRangeCheck.TryParseValue("EQ", "(A, B)", false);
        Assert.Equal("(A, B)", Assert.Single(fallback));
        Assert.Throws<NotSupportedException>(() => ((ICollection<string?>)fallback).Add("Changed"));
        var singleton = EvaluatedRangeCheck.TryParseValue("EQ", "Y", true);
        ((ICollection<string?>)singleton).Add("N"); Assert.Equal(new[] { "Y", "N" }, singleton);
        var values = EvaluatedRangeCheck.TrySplitParseValue("(Y,N)", true);
        ((ICollection<string?>)values).Add("X"); Assert.Equal(new[] { "Y", "N", "X" }, values);
    }

    [Fact]
    public void BuiltComparisonsAndConjunctionsAreImmutableSnapshots()
    {
        var builder = DefaultComparison.CreateBuilder("A", Comparator.EqualTo, "1");
        var comparison = builder.Build();
        builder.AddValue("2");
        Assert.Equal("1", Assert.Single(comparison.Values));
        Assert.Throws<NotSupportedException>(() => ((ICollection<string>)comparison.Values).Add("CHANGED"));
        var andBuilder = DefaultAndConjunction.CreateBuilder(comparison);
        var conjunction = andBuilder.Build();
        andBuilder.AddComparison(DefaultComparison.CreateBuilder("B", Comparator.EqualTo, "2").Build());
        Assert.Same(comparison, Assert.Single(conjunction.Comparisons));
        Assert.Throws<NotSupportedException>(() => ((ICollection<IComparison>)conjunction.Comparisons).Clear());
        var orBuilder = DefaultOrConjunction.CreateBuilder(conjunction);
        var disjunction = orBuilder.Build();
        orBuilder.AddConjunction(DefaultAndConjunction.CreateBuilder().Build());
        Assert.Same(conjunction, Assert.Single(disjunction.Conjunctions));
        Assert.Throws<NotSupportedException>(() => ((ICollection<IAndConjunction>)disjunction.Conjunctions).Clear());
    }

    [Theory]
    [InlineData("界")]
    [InlineData("٢")]
    [InlineData("\u0301")]
    [InlineData("\u017F")]
    [InlineData("\u212A")]
    [InlineData("\U00010400")]
    [InlineData("\U0001D7CE")]
    [InlineData("\U0001D167")]
    public void KeywordBoundariesContinueAcrossJavaLettersDigitsAndMarks(string continuation)
    {
        var parser = new WhereClauseParser();
        Assert.Null(parser.TryParse("AGE EQ" + continuation + " 18"));
        Assert.Null(PredecessorParser.Create().Parse("DM.USUBJID WHERE ARMCD eq" + continuation));
        Assert.False(PredecessorParser.EqOperatorPattern.Match("eq" + continuation, 0).Success);
        var absorbed = Assert.Single(Assert.Single(parser.Parse("WHERE" + continuation + " EQ 1").Conjunctions).Comparisons);
        Assert.Equal("WHERE" + continuation, absorbed.Identifier);
        Assert.Equal(Comparator.EqualTo, absorbed.Comparator);
        Assert.Null(parser.TryParse("AGE EQx 18"));
    }

    [Theory]
    [InlineData("\u00A0")]
    [InlineData("\u1C90")]
    [InlineData("\uD801")]
    [InlineData("\U0001F600")]
    public void KeywordBoundariesEndBeforeJavaNonWordCharacters(string continuation)
    {
        Assert.True(PredecessorParser.EqOperatorPattern.Match("eq" + continuation, 0).Success);
        var comparison = new WhereClauseParser().Parse("AGE EQ" + continuation + " 18");
        Assert.Equal(continuation + " 18", Assert.Single(Assert.Single(Assert.Single(comparison.Conjunctions).Comparisons).Values));
    }

    [Theory]
    [InlineData("\u00A0")]
    [InlineData("\u1C90")]
    [InlineData("\uD801")]
    [InlineData("\U0001F600")]
    public void PredecessorOperatorsEndBeforeJavaNonWordCharacters(string continuation)
    {
        var predecessor = PredecessorParser.Create().Parse("DM.USUBJID WHERE ARMCD eq" + continuation);
        Assert.Equal(continuation, Assert.Single(predecessor!.Conditions).Value);
    }

    [Fact]
    public void EmSpaceEndsAKeywordThenIsTrimmedBeforeTheValue()
    {
        Assert.True(PredecessorParser.EqOperatorPattern.Match("eq\u2003", 0).Success);
        var comparison = Assert.Single(Assert.Single(new WhereClauseParser().Parse("AGE EQ\u2003 18").Conjunctions).Comparisons);
        Assert.Equal("18", Assert.Single(comparison.Values));
        Assert.Null(PredecessorParser.Create().Parse("DM.USUBJID WHERE ARMCD eq\u2003"));
    }

    [Theory]
    [InlineData("I\u017F NULL")]
    [InlineData("I\u017F NOT NULL")]
    [InlineData("\u0130N (Y,N)")]
    [InlineData("\u0131N (Y,N)")]
    public void RegexKeywordCaseFoldingRemainsAsciiLikeJavaCaseInsensitiveOnly(string operation)
    {
        var parser = new WhereClauseParser(WhereClauseParserOptions.CreateBuilder().SetNullChecksAllowed(true).Build());
        Assert.Null(parser.TryParse("FLAG " + operation));
    }

    [Fact]
    public void BuiltPredecessorsKeepImmutableConditionSnapshots()
    {
        var condition = PredecessorCondition.Of("ARMCD", "A");
        var builder = Predecessor.CreateBuilder().SetDatasetName("DM").SetVariableName("USUBJID").AddCondition(condition);
        var predecessor = builder.Build();
        builder.AddCondition(PredecessorCondition.Of("FLAG", "Y"));
        Assert.Same(condition, Assert.Single(predecessor.Conditions));
        Assert.Throws<NotSupportedException>(() => ((ICollection<PredecessorCondition>)predecessor.Conditions).Clear());
        Assert.Equal("DM.USUBJID WHERE ARMCD = 'A'", predecessor.AsText());
    }

    [Fact]
    public void EvaluatedModelsRetainNullFieldsAndSharedMutableLists()
    {
        var unsetWhere = new EvaluatedWhereClause(null, true);
        Assert.Null(unsetWhere.RangeChecks); Assert.True(unsetWhere.IsValid);
        var unsetCriterion = new EvaluatedSelectionCriterion(null, null);
        Assert.Null(unsetCriterion.Dataset); Assert.Null(unsetCriterion.WhereClause);
        var unsetSelection = new EvaluatedSelectionCriteria(null, false);
        Assert.Null(unsetSelection.SelectionCriterionList); Assert.False(unsetSelection.IsValid);
        var checks = new List<EvaluatedRangeCheck>();
        var where = new EvaluatedWhereClause(checks, true);
        Assert.Same(checks, where.RangeChecks);
        checks.Add(new EvaluatedRangeCheck("FLAG", "EQ", ["Y"])); Assert.Single(where.RangeChecks!);
        var criteria = new List<EvaluatedSelectionCriterion>();
        var selection = new EvaluatedSelectionCriteria(criteria, true);
        Assert.Same(criteria, selection.SelectionCriterionList);
        criteria.Add(new EvaluatedSelectionCriterion("DM", where));
        Assert.Same(where, Assert.Single(selection.SelectionCriterionList!).WhereClause);
    }

    [Fact]
    public void EvaluatedRangeCheckBuildersPreserveUnsetFieldsAndSharedLists()
    {
        var builder = new EvaluatedRangeCheck.Builder(); var unset = builder.Build();
        Assert.Null(unset.Variable); Assert.Null(unset.Comparator); Assert.Null(unset.Values);
        var values = new List<string?> { "Y", null };
        builder.SetVariable("FLAG"); builder.SetComparator("EQ"); builder.SetValues(values);
        var check = builder.Build(); Assert.Same(values, check.Values);
        values.Add("N"); Assert.Equal(new string?[] { "Y", null, "N" }, check.Values);
        builder.SetValues((IReadOnlyList<string?>?)null); Assert.Null(builder.Build().Values);
        var fallback = EvaluatedRangeCheck.TryParseValue("EQ", null, false);
        Assert.Null(Assert.Single(fallback));
        Assert.Throws<NotSupportedException>(() => ((ICollection<string?>)fallback).Add("Changed"));
        Assert.Null(Assert.Single(EvaluatedRangeCheck.TrySplitParseValue(null, false)));
        Assert.Equal("Couldn't parse check value: null", Assert.Throws<RangeCheckParseException>(() => EvaluatedRangeCheck.TryParseValue("EQ", null, true)).Message);
        var singleton = EvaluatedRangeCheck.CreateSingletonList(null); singleton.Add("Added"); Assert.Equal(2, singleton.Count);
    }

    [Fact]
    public void ComplexIdentifiersTrimControlCharactersEvenForSingleTokens()
    {
        var options = WhereClauseParserOptions.CreateBuilder().SetComplexNamesAllowed(true).Build();
        var comparison = Assert.Single(Assert.Single(new WhereClauseParser(options).Parse("\u0001FLAG\u0002 EQ Y").Conjunctions).Comparisons);
        Assert.Equal("FLAG", comparison.Identifier);
        var simple = Assert.Single(Assert.Single(new WhereClauseParser().Parse("\u0001FLAG\u0002 EQ Y").Conjunctions).Comparisons);
        Assert.Equal("\u0001FLAG\u0002", simple.Identifier);
    }

    [Fact]
    public void PublicPredecessorOperatorPatternIsAnchoredAtTheRequestedOffset()
    {
        Assert.False(PredecessorParser.EqOperatorPattern.Match("XXeq ", 0).Success);
        var match = PredecessorParser.EqOperatorPattern.Match("XXeq ", 2);
        Assert.True(match.Success);
        Assert.Equal(2, match.Index);
        Assert.False(PredecessorParser.EqOperatorPattern.Match("XXeq界", 2).Success);
        Assert.True(PredecessorParser.EqOperatorPattern.Match("XXeq\u1C90", 2).Success);
        Assert.False(PredecessorParser.EqOperatorPattern.Match("XXeqx", 2).Success);
    }

    [Theory]
    [InlineData("A,B\nC,D", new[] { "A", "B" })]
    [InlineData("A,B\rC,D", new[] { "A", "B" })]
    [InlineData("A,B\r\nC,D", new[] { "A", "B" })]
    [InlineData("\"A\r\nB\",C\nD,E", new[] { "A\nB", "C" })]
    [InlineData("\"A\rB\",C", new[] { "A\nB", "C" })]
    public void RangeCheckCsvReadsOnlyTheFirstLogicalRecord(string value, string[] expected)
    {
        Assert.Equal(expected, EvaluatedRangeCheck.TrySplitParseValue(value, true));
    }

    [Theory]
    [InlineData("A, \"B,C\"", new[] { "A", "B,C" })]
    [InlineData("A,\u2003\"B,C\"", new[] { "A", "B,C" })]
    [InlineData("A,\u00A0\"B,C\"", new[] { "A", "\u00A0\"B,C" })]
    [InlineData("AB\\\"CD,E", new[] { "AB\"CD", "E" })]
    [InlineData("AB\\\\CD,E", new[] { "AB\\CD", "E" })]
    [InlineData("AB\"\"CD,E", new[] { "AB\"CD", "E" })]
    public void RangeCheckCsvPreservesOpenCsvFieldAndWhitespaceState(string value, string[] expected)
    {
        Assert.Equal(expected, EvaluatedRangeCheck.TrySplitParseValue(value, true));
    }

    [Fact]
    public void RangeCheckCsvReturnsCompletedFieldsBeforeAnUnterminatedFinalField()
    {
        var partial = EvaluatedRangeCheck.TrySplitParseValue("A,\"unterminated", true);
        Assert.Equal("A", Assert.Single(partial));
        ((ICollection<string?>)partial).Add("Changed");
        Assert.Equal(2, partial.Count);
        const string incomplete = "\"unterminated";
        Assert.Equal("Couldn't parse check value: " + incomplete, Assert.Throws<RangeCheckParseException>(() => EvaluatedRangeCheck.TrySplitParseValue(incomplete, true)).Message);
        var fallback = EvaluatedRangeCheck.TrySplitParseValue(incomplete, false);
        Assert.Equal(incomplete, Assert.Single(fallback));
        Assert.Throws<NotSupportedException>(() => ((ICollection<string?>)fallback).Add("Changed"));
    }

    [Fact]
    public void StripQuotesRetainsNullAndRemovesAtMostOneQuotePerEnd()
    {
        Assert.Null(EvaluatedRangeCheck.StripQuotes(null!));
        Assert.Equal("", EvaluatedRangeCheck.StripQuotes("\""));
        Assert.Equal("\"Y\"", EvaluatedRangeCheck.StripQuotes("\"\"Y\"\""));
        Assert.Equal("Y", EvaluatedRangeCheck.StripQuotes("\"Y"));
        Assert.Equal("Y", EvaluatedRangeCheck.StripQuotes("Y\""));
    }

    [Fact]
    public void SplitsRangeCheckValuesLikeOpenCsv()
    {
        Assert.Equal(["M", "F, X"], EvaluatedRangeCheck.TryParseValue("IN", """("M","F, X")""", true));
        Assert.Equal(["M", "F, X"], EvaluatedRangeCheck.TryParseValue("IN", """("M", "F, X")""", true));
        Assert.Equal(["Y"], EvaluatedRangeCheck.TryParseValue("EQ", " \"Y\" ", true));
        Assert.Throws<RangeCheckParseException>(() => EvaluatedRangeCheck.TryParseValue("EQ", "(A, B)", true));
        Assert.Throws<RangeCheckParseException>(() => EvaluatedRangeCheck.TrySplitParseValue("   ", true));
    }
}

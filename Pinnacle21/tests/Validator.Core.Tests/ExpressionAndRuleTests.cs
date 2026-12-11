using Pinnacle21.Validator;
using Pinnacle21.Validator.Api.Model;
using Pinnacle21.Validator.Data;
using Pinnacle21.Validator.Rules;
using Pinnacle21.Validator.Rules.Expressions;
using Pinnacle21.Validator.Settings;

namespace Validator.Core.Tests;

public sealed class ExpressionAndRuleTests
{
    [Fact]
    public void ExpressionParserEvaluatesLocalFunctionsAndRemoteValues()
    {
        var factory = new DataEntryFactory();
        var local = Record(factory, ("AGE", "21"), ("USUBJID", "01"));
        var remote = Record(factory, ("CODE", "A"));

        var expression = ASTExpressionParser.CreateFrom(
            "`AGE` >= 18 && :STARTSWITH(`USUBJID`, '0') && [CODE] == 'A'",
            factory: factory);

        Assert.True(expression.Evaluate(local, remote));
        Assert.Equal(new[] { "AGE", "USUBJID" }, expression.GetVariables().OrderBy(x => x));
        Assert.Equal(new[] { "CODE" }, expression.GetRemoteVariables());
    }

    [Fact]
    public void ExpressionParserReportsInvalidSyntax()
    {
        Assert.Throws<SyntaxException>(() => ASTExpressionParser.CreateFrom("`AGE` >>> 1"));
    }

    [Fact]
    public void RecordRulesValidateRequiredRegexAndMatchValues()
    {
        using var session = Session();
        var record = Record(session.DataEntryFactory, ("VALUE", "AB"), ("STATUS", "Y"));

        var required = ValidationRuleFactory.Create(
            new RuleDefinition("R-REQ", "REQUIRED").WithProperty("Variable", "VALUE"), session, "TEST");
        var regex = ValidationRuleFactory.Create(
            new RuleDefinition("R-REGEX", "REGEX").WithProperty("Variable", "VALUE").WithProperty("Test", "[A-Z]{2}"), session, "TEST");
        var match = ValidationRuleFactory.Create(
            new RuleDefinition("R-MATCH", "MATCH").WithProperty("Variable", "STATUS").WithProperty("Terms", "Y,N"), session, "TEST");

        Assert.True(required.Validate(record));
        Assert.True(regex.Validate(record));
        Assert.True(match.Validate(record));

        var invalid = Record(session.DataEntryFactory, ("VALUE", "a1"), ("STATUS", "X"));
        Assert.False(regex.Validate(invalid));
        Assert.False(match.Validate(invalid));
    }

    [Fact]
    public void ConditionalAndUniqueRulesHonorWhenAndDuplicates()
    {
        using var session = Session();
        var condition = ValidationRuleFactory.Create(
            new RuleDefinition("R-COND", "CONDITION")
                .WithProperty("Test", "`STATUS` == 'Y'")
                .WithProperty("When", "`ACTIVE` == 1"),
            session,
            "TEST");
        var unique = ValidationRuleFactory.Create(
            new RuleDefinition("R-UNIQ", "UNIQUE").WithProperty("Variable", "USUBJID"), session, "TEST");

        var first = Record(session.DataEntryFactory, ("STATUS", "Y"), ("ACTIVE", "1"), ("USUBJID", "01"));
        var second = Record(session.DataEntryFactory, ("STATUS", "N"), ("ACTIVE", "1"), ("USUBJID", "01"));
        var skipped = Record(session.DataEntryFactory, ("STATUS", "N"), ("ACTIVE", "0"), ("USUBJID", "02"));

        Assert.True(condition.Validate(first));
        Assert.False(condition.Validate(second));
        Assert.Null(condition.Validate(skipped));
        Assert.True(unique.Validate(first));
        Assert.False(unique.Validate(second));
    }

    [Fact]
    public void ConditionalRuleAcceptsPercentInLabelsAndFuzzyComparison()
    {
        using var session = Session();
        var rule = ValidationRuleFactory.Create(
            new RuleDefinition("R-PERCENT", "CONDITION")
                .WithProperty("Test", "VALUE %= 1 && :STARTSWITH(LABEL, 'Treatment Compliance (%)')"),
            session, "TEST");

        Assert.True(rule.Validate(Record(session.DataEntryFactory, ("VALUE", "1.0001"), ("LABEL", "Treatment Compliance (%)"))));
        Assert.False(rule.Validate(Record(session.DataEntryFactory, ("VALUE", "1.5"), ("LABEL", "Treatment Compliance (%)"))));
    }

    [Theory]
    [InlineData("LABEL == '%Variable.Config.Label%'")]
    [InlineData("LABEL == '%System.CDISC SDTM CT.Version%'")]
    public void ConditionalRuleRejectsUnresolvedPlaceholders(string expression)
    {
        using var session = Session();
        var definition = new RuleDefinition("R-MISSING", "CONDITION").WithProperty("Test", expression);

        var exception = Assert.Throws<ConfigurationException>(() => ValidationRuleFactory.Create(definition, session, "TEST"));

        Assert.Contains("Unresolved magic variable in rule R-MISSING", exception.Message);
    }

    [Fact]
    public void LookupVariableAndSearchExpressionsUseJavaLocalRemoteSemantics()
    {
        using var session = Session();
        var local = Record(session.DataEntryFactory, ("USUBJID", "01"), ("RFENDTC", "2025-11-29"));
        var reference = Record(session.DataEntryFactory, ("USUBJID", "01"), ("RFENDTC", "2025-11-29"));

        var variable = ASTExpressionParser.CreateLookupFrom(
            "USUBJID == [USUBJID]",
            true,
            session.Options,
            session.DataEntryFactory);
        Assert.True(variable.Evaluate(local, reference));
        Assert.Equal(new[] { "USUBJID" }, variable.GetVariables());
        Assert.Equal(new[] { "USUBJID" }, variable.GetRemoteVariables());

        var search = ASTExpressionParser.CreateLookupFrom(
            "RFENDTC != ''",
            false,
            session.Options,
            session.DataEntryFactory);
        Assert.True(search.Evaluate(local, reference));
        Assert.Empty(search.GetVariables());
        Assert.Equal(new[] { "RFENDTC" }, search.GetRemoteVariables());
    }

    [Fact]
    public void LookupRuleMatchesAReferenceSource()
    {
        var path = Path.Combine(Path.GetTempPath(), $"validator-ref-{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, "USUBJID,CODE\n01,A\n");
        var provider = new SourceProvider();
        provider.Add(SourceOptions.FromFile(path, "REF"));
        using var session = new ValidationSession(provider);
        Assert.Equal(new[] { "CODE", "USUBJID" }, session.GetReference("REF")[0].Variables.OrderBy(x => x));
        var rule = ValidationRuleFactory.Create(
            new RuleDefinition("R-LOOKUP", "LOOKUP")
                .WithProperty("From", "REF")
                .WithProperty("Search", "`USUBJID` == [USUBJID]"),
            session,
            "TEST");

        try
        {
            var matching = Record(session.DataEntryFactory, ("USUBJID", "01"));
            var missing = Record(session.DataEntryFactory, ("USUBJID", "02"));

            Assert.True(rule.Validate(matching));
            Assert.False(rule.Validate(missing));
        }
        finally
        {
            provider.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void DatasetRulesValidateFindPropertyAndVariableLength()
    {
        using var session = Session();
        var source = new SourceDetails { Name = "DM", Location = "memory" };
        source.AddVariable(new VariableDetails { Name = "SEX", Position = 1, Type = "text", Length = 1 });
        source.AddVariable(new VariableDetails { Name = "COMMENT", Position = 2, Type = "text", Length = 5 });
        var first = Record(session.DataEntryFactory, source, ("SEX", "M"), ("COMMENT", "abcd"));
        var second = Record(session.DataEntryFactory, source, ("SEX", "F"), ("COMMENT", "xy"));

        var find = ValidationRuleFactory.Create(
            new RuleDefinition("R-FIND", "FIND")
                .WithProperty("Variable", "SEX")
                .WithProperty("Terms", "M,F")
                .WithProperty("Match", "2"),
            session,
            "DM");
        var length = ValidationRuleFactory.Create(
            new RuleDefinition("R-LENGTH", "VARLENGTH")
                .WithProperty("Variable", "COMMENT")
                .WithProperty("Minimum", "2")
                .WithProperty("Maximum", "4")
                .WithProperty("Count", "Length"),
            session,
            "DM");

        find.Validate(first);
        find.Validate(second);
        length.Validate(first);
        length.Validate(second);

        Assert.True(find.ValidateDataset(source));
        Assert.True(length.ValidateDataset(source));
    }

    [Fact]
    public void MagicVariableExpandsRuleForMatchingVariables()
    {
        using var session = Session();
        var template = new Template("DM");
        template.DefineVariable(new Definition(DefinitionTarget.Variable, "A")
            .WithProperty("Config", "Y")
            .WithProperty("Label", "Alpha"));
        template.DefineVariable(new Definition(DefinitionTarget.Variable, "B")
            .WithProperty("Config", "Y")
            .WithProperty("Label", "Beta"));
        var rule = new RuleDefinition("R-MAGIC", "REQUIRED")
            .WithProperty("Variable", "%Variables%")
            .WithProperty("Message", "Missing %Variable.Name%");
        var manager = new ConfigurationManager();
        manager.Define(template);
        template.Rules.Add(rule);
        using var source = new InMemoryDataSource("DM", ["A", "B"],
            [new Dictionary<string, object?> { ["A"] = "ok", ["B"] = null }]);

        var created = manager.CreateRules("DM", source, session, false);

        Assert.Equal(2, created.Count);
        Assert.Contains(created, x => x.Metadata.Context == "A");
        Assert.Contains(created, x => x.Metadata.Context == "B");
    }

    [Fact]
    public void MagicVariableSupportsPatternCapturesAndPropertyReplacement()
    {
        using var session = Session();
        var template = new Template("DM");
        template.DefineVariable(new Definition(DefinitionTarget.Variable, "Q01")
            .WithProperty("Config", "Y")
            .WithProperty("Label", "Question 01"));
        template.DefineVariable(new Definition(DefinitionTarget.Variable, "QAB")
            .WithProperty("Config", "Y")
            .WithProperty("Label", "Question AB"));
        template.Rules.Add(new RuleDefinition("R-PATTERN", "REQUIRED")
            .WithProperty("Variable", "%Variables[Q#*]%")
            .WithProperty("Message", "Missing %Variable.1%"));
        var manager = new ConfigurationManager();
        manager.Define(template);
        using var source = new InMemoryDataSource("DM", ["Q01", "QAB"],
            [new Dictionary<string, object?> { ["Q01"] = null, ["QAB"] = "ok" }]);

        var created = manager.CreateRules("DM", source, session, false);

        var rule = Assert.Single(created);
        Assert.Equal("Q01", rule.Metadata.Context);
        Assert.Equal("Missing 01", rule.Metadata.Message);
    }

    [Fact]
    public void MagicVariableSupportsBracketClausesContainingPercentTokens()
    {
        using var session = Session();
        var template = new Template("DM");
        template.DefineVariable(new Definition(DefinitionTarget.Variable, "DMSEQ")
            .WithProperty("Config", "Y"));
        template.DefineVariable(new Definition(DefinitionTarget.Variable, "DOMAIN")
            .WithProperty("Config", "Y"));
        template.Rules.Add(new RuleDefinition("R-BRACKET", "REQUIRED")
            .WithProperty("Variable", "%Variables[%Domain%SEQ]%"));
        var manager = new ConfigurationManager();
        manager.Define(template);
        using var source = new InMemoryDataSource("DM", ["DMSEQ", "DOMAIN"],
            [new Dictionary<string, object?> { ["DMSEQ"] = null, ["DOMAIN"] = "01" }]);

        var created = manager.CreateRules("DM", source, session, false);

        Assert.Single(created);
        Assert.Equal("DMSEQ", created[0].Metadata.Context);
    }
    [Fact]
    public void MagicVariableReplacesBareVariableInMatchWhenExpressionUsesDomainToken()
    {
        using var session = Session();
        var template = new Template("DM");
        template.DefineVariable(new Definition(DefinitionTarget.Variable, "DMTESTCD")
            .WithProperty("Config", "Y"));
        template.Rules.Add(new RuleDefinition("R-MATCH", "MATCH")
            .WithProperty("Variable", "%Variables[*TESTCD]%")
            .WithProperty("Terms", "%Variable.CodeList.Values%")
            .WithProperty("When", "%Variable% != ''"));
        var manager = new ConfigurationManager();
        manager.Define(template);
        using var source = new InMemoryDataSource("DM", ["DMTESTCD"],
            [new Dictionary<string, object?> { ["DMTESTCD"] = "A" }]);

        var created = manager.CreateRules("DM", source, session, false);

        Assert.Single(created);
        Assert.DoesNotContain('%', created[0].Metadata.Context);
    }
    [Fact]
    public void MagicVariableExpandsClauseDependencyContext()
    {
        using var session = Session();
        var template = new Template("DM");
        var value = new Definition(DefinitionTarget.Variable, "VALUE")
            .WithProperty("Config", "Y")
            .WithProperty("CodeList", "Y");
        value.AddDependency(new Definition(DefinitionTarget.Variable, "VALUE")
            .WithProperty("Expression", "STATUS == 'Y'")
            .WithProperty("CodeList", "Y")
            .WithProperty("CodeList.Values", "A")
            .WithProperty("CodeList.Name", "Test Terms")
            .WithProperty("@Clause", "Y"));
        template.DefineVariable(value);
        template.Rules.Add(new RuleDefinition("R-CLAUSE", "MATCH")
            .WithProperty("Variable", "+%Variables.@Clause.CodeList%")
            .WithProperty("Terms", "%Variable.@Clause.CodeList.Values%")
            .WithProperty("When", "%Variable.@Clause.Expression%"));
        var manager = new ConfigurationManager();
        manager.Define(template);
        using var source = new InMemoryDataSource("DM", ["VALUE", "STATUS"],
            [new Dictionary<string, object?> { ["VALUE"] = "A", ["STATUS"] = "Y" }]);

        var created = manager.CreateRules("DM", source, session, false);

        var rule = Assert.Single(created);
        Assert.Equal("VALUE", rule.Metadata.Context.Split('.', 2)[0]);
        Assert.True(rule.Validate(source.GetRecords().Single()));
    }

    [Fact]
    public void PropertyReplacerSupportsFallbackAndOptionalValues()
    {
        var replacer = new PropertyReplacer("Study", key => key switch
        {
            "Name" => "ABC",
            "fallback" => "fallback",
            _ => null
        });

        Assert.Equal("ABC", replacer.Replace("%Study.Name%"));
        Assert.Equal("fallback", replacer.Replace("%Study.Missing|fallback%"));
        Assert.Equal("", replacer.Replace("%Study.Missing?%"));
        Assert.Equal("'ABC'", replacer.Replace("'%Study.Name%'"));
    }

    private static ValidationSession Session() => new(new SourceProvider());

    private static IDataRecord Record(DataEntryFactory factory, params (string Name, string Value)[] values) =>
        Record(factory, new SourceDetails { Name = "TEST", Location = "memory" }, values);

    private static IDataRecord Record(DataEntryFactory factory, SourceDetails source, params (string Name, string Value)[] values) =>
        new DataRecordImpl(
            new DataDetails(1),
            source,
            values.ToDictionary(value => value.Name, value => factory.Create(value.Value), StringComparer.OrdinalIgnoreCase));
}

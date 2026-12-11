using System.Globalization;
using System.Text;
using System.Xml.Linq;
using System.Xml.XPath;
using Pinnacle21.Define.Models;
using Pinnacle21.Define.Models.Arm;
using Pinnacle21.Define.Parsers.Xml;

namespace Pinnacle21.Define.Core.Tests;

public class DefineMetadataTests
{
    [Theory]
    [InlineData("http://www.cdisc.org/ns/def/v2.0", null)]
    [InlineData("http://www.cdisc.org/ns/def/v2.1", null)]
    [InlineData("http://www.cdisc.org/ns/def/v2.0", "")]
    [InlineData("http://www.cdisc.org/ns/def/v2.1", "")]
    [InlineData("http://www.cdisc.org/ns/def/v2.0", "IT.A")]
    [InlineData("http://www.cdisc.org/ns/def/v2.1", "IT.A")]
    public void BodyParserWhereClauseLookupKeepsFirstDefinitionForNullableAndDuplicateOids(string defineUri, string? oid)
    {
        var document = XDocument.Parse($"""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="{defineUri}">
              <Study><MetaDataVersion>
                <ItemGroupDef OID="IG.DM" Name="DM"><ItemRef/></ItemGroupDef>
                <ItemDef Name="FIRST"/><ItemDef Name="SECOND"/>
                <def:WhereClauseDef OID="WC.A">
                  <RangeCheck Comparator="EQ"><CheckValue>Y</CheckValue></RangeCheck>
                </def:WhereClauseDef>
              </MetaDataVersion></Study>
            </ODM>
            """);
        foreach (var definition in document.Descendants().Where(element => element.Name.LocalName == "ItemDef"))
            definition.SetAttributeValue("OID", oid);
        document.Descendants().Single(element => element.Name.LocalName == "RangeCheck").SetAttributeValue("ItemOID", oid);
        document.Descendants().Single(element => element.Name.LocalName == "ItemRef").SetAttributeValue("ItemOID", oid);

        var where = Assert.Single(new XMLParser(document).Parse(false).GetWhereClauses());
        var check = Assert.Single(where.GetRangeChecks());
        Assert.Equal("FIRST", check.ItemOid);
        Assert.Equal(oid is null ? null : "DM", check.ItemGroupOid);
        Assert.Equal("Y", check.Value);
    }

    [Theory]
    [InlineData("http://www.cdisc.org/ns/def/v2.0")]
    [InlineData("http://www.cdisc.org/ns/def/v2.1")]
    public void BodyParserUsesTrimmedOriginForPredecessorAndNormalizesBlankValueListReferences(string defineUri)
    {
        var document = XDocument.Parse($"""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="{defineUri}">
              <Study><MetaDataVersion>
                <ItemGroupDef OID="IG.DM" Name="DM"><ItemRef ItemOID="IT.A"/></ItemGroupDef>
                <ItemDef OID="IT.A" Name="A">
                  <def:Origin Type=" Predecessor ">
                    <Description><TranslatedText>  Previous variable  </TranslatedText></Description>
                  </def:Origin>
                  <def:ValueListRef ValueListOID=" &#x9; "/>
                </ItemDef>
              </MetaDataVersion></Study>
            </ODM>
            """);
        var item = Assert.Single(Assert.Single(new XMLParser(document).Parse(false).GetItemGroups()).GetItems());
        Assert.Equal("Predecessor", item.Origin);
        Assert.Equal("Previous variable", item.Predecessor);
        Assert.Equal("", item.ValueListOid);
    }

    [Theory]
    [InlineData(typeof(Item), "SetOID", "GetOID", nameof(Item.Oid), false)]
    [InlineData(typeof(ItemGroup), "SetOID", "GetOID", nameof(ItemGroup.Oid), true)]
    [InlineData(typeof(AnalysisResult), "SetOID", "GetOID", nameof(AnalysisResult.Oid), false)]
    [InlineData(typeof(ResultDisplay), "SetOID", "GetOID", nameof(ResultDisplay.Oid), false)]
    [InlineData(typeof(AnalysisResult), "SetParameterOID", null, nameof(AnalysisResult.ParameterOid), false)]
    public void JavaOidAliasesKeepFluentReturnsNullableValuesAndModelSpecificTrim(Type type, string setterName, string? getterName, string propertyName, bool trim)
    {
        var model = Activator.CreateInstance(type)!;
        var setter = type.GetMethod(setterName, [typeof(string)]);
        Assert.NotNull(setter);
        Assert.Equal(type, setter.ReturnType);
        var property = type.GetProperty(propertyName)!;
        var getter = getterName is null ? null : type.GetMethod(getterName, Type.EmptyTypes);
        if (getterName is not null) Assert.NotNull(getter);
        foreach (var value in new string?[] { "\u001f OID \u001f", "\u2003OID\u2003", "", null })
        {
            Assert.Same(model, setter.Invoke(model, [value]));
            var expected = trim && value is not null ? value.Trim('\u001f', ' ') : value;
            Assert.Equal(expected, property.GetValue(model));
            if (getter is not null) Assert.Equal(expected, getter.Invoke(model, null));
        }
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(" QNAM.TEST ", "TEST")]
    [InlineData("QNAM.", "")]
    [InlineData("qnam.TEST", "qnam.TEST")]
    [InlineData("QNAM.QNAM.TEST", "QNAM.TEST")]
    public void ItemBaseNameAccessorRemovesOnlyOneCaseSensitivePrefix(string? name, string? expected)
    {
        var item = new Item().SetName(name);
        Assert.Equal(expected, item.GetBaseName());
        Assert.Equal(item.BaseName, item.GetBaseName());
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("Yes", true)]
    [InlineData("yes", false)]
    [InlineData(" Yes ", false)]
    [InlineData("No", false)]
    public void RawFlagAccessorsPreserveJavaCaseSensitiveYesChecks(string? value, bool expected)
    {
        var item = new Item().SetHasNoData(value).SetNonStandard(value);
        var group = new ItemGroup().SetHasNoData(value).SetNonStandard(value);
        var codeList = new CodeList().SetNonStandard(value);
        Assert.Equal(expected, item.GetHasNoData());
        Assert.Equal(expected, group.GetHasNoData());
        Assert.Equal(value, item.GetHasNoDataString());
        Assert.Equal(value, group.GetHasNoDataString());
        Assert.Equal(value, item.GetIsNonStandardString());
        Assert.Equal(value, group.GetIsNonStandardString());
        Assert.Equal(value, codeList.GetIsNonStandardString());
        Assert.Equal(expected, item.IsNonStandard);
        Assert.Equal(expected, group.IsNonStandard);
        Assert.Equal(expected, codeList.IsNonStandard);
    }

    [Theory]
    [InlineData(typeof(Method), "SetOid", nameof(Method.Oid), true)]
    [InlineData(typeof(Method), "SetName", nameof(Method.Name), true)]
    [InlineData(typeof(Method), "SetType", nameof(Method.Type), true)]
    [InlineData(typeof(Method), "SetDescription", nameof(Method.Description), true)]
    [InlineData(typeof(Method), "SetLanguage", nameof(Method.Language), true)]
    [InlineData(typeof(Method), "SetDocumentOid", nameof(Method.DocumentOid), true)]
    [InlineData(typeof(Method), "SetPages", nameof(Method.Pages), true)]
    [InlineData(typeof(Method), "SetFirstPage", nameof(Method.FirstPage), true)]
    [InlineData(typeof(Method), "SetLastPage", nameof(Method.LastPage), true)]
    [InlineData(typeof(Method), "SetExpressionContext", nameof(Method.ExpressionContext), true)]
    [InlineData(typeof(Method), "SetExpressionCode", nameof(Method.ExpressionCode), true)]
    [InlineData(typeof(Comment), "SetOid", nameof(Comment.Oid), true)]
    [InlineData(typeof(Comment), "SetDescription", nameof(Comment.Description), true)]
    [InlineData(typeof(Comment), "SetDocumentOid", nameof(Comment.DocumentOid), true)]
    [InlineData(typeof(Comment), "SetPages", nameof(Comment.Pages), true)]
    [InlineData(typeof(Comment), "SetFirstPage", nameof(Comment.FirstPage), true)]
    [InlineData(typeof(Comment), "SetLastPage", nameof(Comment.LastPage), true)]
    [InlineData(typeof(Pinnacle21.Define.Models.Dictionary), "SetOid", nameof(Pinnacle21.Define.Models.Dictionary.Oid), true)]
    [InlineData(typeof(Pinnacle21.Define.Models.Dictionary), "SetName", nameof(Pinnacle21.Define.Models.Dictionary.Name), true)]
    [InlineData(typeof(Pinnacle21.Define.Models.Dictionary), "SetDataType", nameof(Pinnacle21.Define.Models.Dictionary.DataType), true)]
    [InlineData(typeof(Pinnacle21.Define.Models.Dictionary), "SetDictionary", nameof(Pinnacle21.Define.Models.Dictionary.DictionaryName), true)]
    [InlineData(typeof(Pinnacle21.Define.Models.Dictionary), "SetVersion", nameof(Pinnacle21.Define.Models.Dictionary.Version), true)]
    [InlineData(typeof(Pinnacle21.Define.Models.Dictionary), "SetCommentOid", nameof(Pinnacle21.Define.Models.Dictionary.CommentOid), false)]
    [InlineData(typeof(Standard), "SetOid", nameof(Standard.Oid), false)]
    [InlineData(typeof(Standard), "SetName", nameof(Standard.Name), false)]
    [InlineData(typeof(Standard), "SetType", nameof(Standard.Type), false)]
    [InlineData(typeof(Standard), "SetPublishingSet", nameof(Standard.PublishingSet), false)]
    [InlineData(typeof(Standard), "SetVersion", nameof(Standard.Version), false)]
    [InlineData(typeof(Standard), "SetStatus", nameof(Standard.Status), false)]
    [InlineData(typeof(Standard), "SetCommentOid", nameof(Standard.CommentOid), false)]
    [InlineData(typeof(Description), "SetLanguage", nameof(Description.Language), false)]
    [InlineData(typeof(Description), "SetText", nameof(Description.Text), false)]
    [InlineData(typeof(DocumentReference), "SetDocumentId", nameof(DocumentReference.DocumentId), false)]
    [InlineData(typeof(DocumentReference), "SetPages", nameof(DocumentReference.Pages), false)]
    [InlineData(typeof(Document), "SetOid", nameof(Document.Oid), true)]
    [InlineData(typeof(Document), "SetTitle", nameof(Document.Title), true)]
    [InlineData(typeof(Document), "SetHref", nameof(Document.Href), true)]
    public void ExistingBasicModelSettersMatchJavaTrimAndFluentReturnSemantics(Type type, string method, string property, bool trim)
    {
        var setter = type.GetMethod(method, [typeof(string)]);
        Assert.NotNull(setter); Assert.Equal(type, setter.ReturnType);
        var getter = type.GetProperty(property)!;
        var model = Activator.CreateInstance(type)!;
        const string text = "\u001f Value \u001f";
        Assert.Same(model, setter.Invoke(model, [text]));
        Assert.Equal(trim ? "Value" : text, getter.GetValue(model));
        Assert.Same(model, setter.Invoke(model, ["\u2003Value\u2003"]));
        Assert.Equal("\u2003Value\u2003", getter.GetValue(model));
        Assert.Same(model, setter.Invoke(model, [null])); Assert.Null(getter.GetValue(model));
    }

    [Fact]
    public void MetadataVersionsShareDefaultClassesAndModernPrefixesLikeJava()
    {
        Assert.Same(DefineMetadata.V1.Classes, DefineMetadata.V2.Classes);
        Assert.Same(DefineMetadata.V2.Classes, DefineMetadata.V2_1.Classes);
        Assert.Same(DefineMetadata.V2.Prefixes, DefineMetadata.V2_1.Prefixes);
        Assert.NotSame(DefineMetadata.V1.Prefixes, DefineMetadata.V2.Prefixes);
        Assert.Equal("ValueList.", DefineMetadata.V1.Prefixes.ValueList);
        Assert.Equal("VL.", DefineMetadata.V2_1.Prefixes.ValueList);
        var classes = Assert.IsAssignableFrom<ISet<string>>(DefineMetadata.V1.Classes.Adam());
        classes.Clear(); Assert.Equal(11, DefineMetadata.V2_1.Classes.Adam().Count);
        Assert.NotSame(DefineMetadata.V1.Namespaces, DefineMetadata.V2.Namespaces);
        Assert.NotSame(DefineMetadata.V2.Namespaces, DefineMetadata.V2_1.Namespaces);
        Assert.NotSame(DefineMetadata.V2.Standards, DefineMetadata.V2_1.Standards);
    }

    [Theory]
    [InlineData(typeof(AnalysisDatasets), "SetCommentOid", nameof(AnalysisDatasets.CommentOid))]
    [InlineData(typeof(ProgrammingCode), "SetContext", nameof(ProgrammingCode.Context))]
    [InlineData(typeof(ProgrammingCode), "SetCode", nameof(ProgrammingCode.Code))]
    [InlineData(typeof(AnalysisResult), "SetOid", nameof(AnalysisResult.Oid))]
    [InlineData(typeof(AnalysisResult), "SetParameterOid", nameof(AnalysisResult.ParameterOid))]
    [InlineData(typeof(AnalysisResult), "SetParamcdDataset", nameof(AnalysisResult.ParamcdDataset))]
    [InlineData(typeof(AnalysisResult), "SetAnalysisReason", nameof(AnalysisResult.AnalysisReason))]
    [InlineData(typeof(AnalysisResult), "SetAnalysisPurpose", nameof(AnalysisResult.AnalysisPurpose))]
    [InlineData(typeof(ResultDisplay), "SetOid", nameof(ResultDisplay.Oid))]
    [InlineData(typeof(ResultDisplay), "SetName", nameof(ResultDisplay.Name))]
    public void ArmStringSettersKeepRawNullableTextAndFluentReturnTypes(Type type, string method, string property)
    {
        var setter = type.GetMethod(method, [typeof(string)]);
        Assert.NotNull(setter); Assert.Equal(type, setter.ReturnType);
        var getter = type.GetProperty(property)!;
        var model = Activator.CreateInstance(type)!;
        foreach (var value in new string?[] { "\u001f Value \u001f", "\u2003Value\u2003", "", null })
        {
            Assert.Same(model, setter.Invoke(model, [value])); Assert.Equal(value, getter.GetValue(model));
        }
    }

    [Theory]
    [InlineData(typeof(AnalysisVariable), "SetItem", nameof(AnalysisVariable.Item), typeof(Item))]
    [InlineData(typeof(AnalysisDataset), "SetItemGroup", nameof(AnalysisDataset.ItemGroup), typeof(ItemGroup))]
    [InlineData(typeof(AnalysisDataset), "SetWhereClause", nameof(AnalysisDataset.WhereClause), typeof(WhereClause))]
    [InlineData(typeof(AnalysisDatasets), "SetComment", nameof(AnalysisDatasets.Comment), typeof(Comment))]
    [InlineData(typeof(ProgrammingCode), "SetDocumentReference", nameof(ProgrammingCode.DocumentReference), typeof(DocumentReference))]
    [InlineData(typeof(Documentation), "SetDescription", nameof(Documentation.Description), typeof(Description))]
    [InlineData(typeof(AnalysisResult), "SetDescription", nameof(AnalysisResult.Description), typeof(Description))]
    [InlineData(typeof(AnalysisResult), "SetAnalysisDatasets", nameof(AnalysisResult.AnalysisDatasets), typeof(AnalysisDatasets))]
    [InlineData(typeof(AnalysisResult), "SetDocumentation", nameof(AnalysisResult.Documentation), typeof(Documentation))]
    [InlineData(typeof(AnalysisResult), "SetProgrammingCode", nameof(AnalysisResult.ProgrammingCode), typeof(ProgrammingCode))]
    [InlineData(typeof(ResultDisplay), "SetDescription", nameof(ResultDisplay.Description), typeof(Description))]
    [InlineData(typeof(ResultDisplay), "SetDocumentReference", nameof(ResultDisplay.DocumentReference), typeof(DocumentReference))]
    public void ArmObjectSettersKeepSharedNullableReferencesAndFluentReturnTypes(Type type, string method, string property, Type valueType)
    {
        var setter = type.GetMethod(method, [valueType]);
        Assert.NotNull(setter); Assert.Equal(type, setter.ReturnType);
        var getter = type.GetProperty(property)!;
        var model = Activator.CreateInstance(type)!; var value = Activator.CreateInstance(valueType)!;
        Assert.Same(model, setter.Invoke(model, [value])); Assert.Same(value, getter.GetValue(model));
        Assert.Same(model, setter.Invoke(model, [null])); Assert.Null(getter.GetValue(model));
    }

    [Fact]
    public void ArmAddAllKeepsDuplicatesNullEntriesAndCopiesInputIntoLiveViews()
    {
        var variable = new AnalysisVariable(); var dataset = new AnalysisDataset();
        var variables = dataset.GetAnalysisVariables(); var inputVariables = new List<AnalysisVariable> { variable, null!, variable };
        Assert.Same(dataset, dataset.AddAll(inputVariables)); inputVariables.Clear();
        Assert.Equal(new[] { variable, null!, variable }, variables);
        Assert.Same(dataset, dataset.Add(null!)); Assert.Null(variables[^1]);
        Assert.Throws<ArgumentNullException>(() => dataset.AddAll(null!)); Assert.Equal(4, variables.Count);

        var datasets = new AnalysisDatasets(); var datasetView = datasets.GetDatasets();
        var inputDatasets = new List<AnalysisDataset> { dataset, null!, dataset };
        Assert.Same(datasets, datasets.AddAll(inputDatasets)); inputDatasets.Clear();
        Assert.Equal(new[] { dataset, null!, dataset }, datasetView);
        Assert.Same(datasets, datasets.AddAll(null)); Assert.Equal(3, datasetView.Count);
        Assert.Same(datasets, datasets.Add(null!)); Assert.Null(datasetView[^1]);

        var result = new AnalysisResult(); var display = new ResultDisplay(); var results = display.GetAnalysisResults();
        var inputResults = new List<AnalysisResult> { result, null!, result };
        Assert.Same(display, display.AddAll(inputResults)); inputResults.Clear();
        Assert.Equal(new[] { result, null!, result }, results);
        Assert.Same(display, display.AddAll(null)); Assert.Equal(3, results.Count);
        Assert.Same(display, display.Add(null!)); Assert.Null(results[^1]);

        var reference = new DocumentReference(); var documentation = new Documentation();
        var references = documentation.GetDocumentReferences();
        Assert.Same(documentation, documentation.AddDocumentReference(null)); Assert.Empty(references);
        Assert.Same(documentation, documentation.AddDocumentReference(reference).AddDocumentReference(reference));
        Assert.Equal(new[] { reference, reference }, references); references.Add(null!);
        Assert.Same(references, documentation.GetDocumentReferences()); Assert.Null(references[^1]);
    }

    [Theory]
    [InlineData("SetName", nameof(Rule.Name))]
    [InlineData("SetId", nameof(Rule.Id))]
    [InlineData("SetCategory", nameof(Rule.Category))]
    [InlineData("SetMessage", nameof(Rule.Message))]
    [InlineData("SetDescription", nameof(Rule.Description))]
    [InlineData("SetType", nameof(Rule.Type))]
    [InlineData("SetPublisherId", nameof(Rule.PublisherId))]
    [InlineData("SetImpact", nameof(Rule.Impact))]
    public void RuleBuilderStringSettersKeepRawNullableTextAndFluentReturns(string method, string property)
    {
        var setter = typeof(Rule.Builder).GetMethod(method, [typeof(string)]);
        Assert.NotNull(setter); Assert.Equal(typeof(Rule.Builder), setter.ReturnType);
        var builder = Rule.NewBuilder().SetProperties(new Dictionary<string, string?>());
        var getter = typeof(Rule).GetProperty(property)!;
        foreach (var value in new string?[] { "\u001f Value \u001f", "\u2003Value\u2003", "", null })
        {
            Assert.Same(builder, setter.Invoke(builder, [value])); Assert.Equal(value, getter.GetValue(builder.Build()));
        }
    }

    [Fact]
    public void RuleBuilderKeepsNullableFlagsAndPreviouslyBuiltInstances()
    {
        var properties = new Dictionary<string, string?> { ["Min"] = "1" };
        var builder = Rule.NewBuilder(); Assert.Same(builder, builder.SetProperties(properties));
        foreach (var flag in new bool?[] { null, true, false })
        {
            Assert.Same(builder, builder.SetIsMetadata(flag).SetIgnoringContext(flag));
            var rule = builder.Build(); Assert.Equal(flag, rule.IsMetadata); Assert.Equal(flag, rule.IgnoringContext);
        }
        var previous = builder.SetName(" Original ").Build();
        builder.SetName("Replacement").SetProperties(new Dictionary<string, string?> { ["Min"] = "3" });
        properties["Min"] = "2";
        Assert.Equal(" Original ", previous.Name); Assert.Equal("2", previous.Properties["Min"]);
        Assert.Equal("Replacement", builder.Build().Name); Assert.Equal("3", builder.Build().Properties["Min"]);
        Assert.Same(builder, builder.SetProperties(null!)); Assert.Throws<ArgumentNullException>(builder.Build);
    }

    [Fact]
    public void RuleComparatorAndSimpleReferenceConstructorsPreserveJavaNullAndRawValues()
    {
        var missing = new Rule(null, null, null, null, null, null, null, null, null, null);
        var first = new Rule(null, " A ", null, null, null, null, null, null, null, null);
        var second = new Rule(null, "B", null, null, null, null, null, null, null, null);
        Assert.True(Rule.RuleIdComparer.Compare(first, second) < 0);
        Assert.True(Rule.RuleIdComparer.Compare(second, missing) < 0);
        Assert.True(Rule.RuleIdComparer.Compare(missing, first) > 0);
        Assert.Equal(0, Rule.RuleIdComparer.Compare(missing, missing));
        Assert.Throws<NullReferenceException>(() => Rule.RuleIdComparer.Compare(null, first));
        Assert.Throws<NullReferenceException>(() => Rule.RuleIdComparer.Compare(first, null));
        var reference = new RuleRef(" RULE ", null); Assert.Equal(" RULE ", reference.RuleId); Assert.Null(reference.IsActive);
        Assert.Null(new RuleRef(null, false).RuleId);
        var prototype = new Prototype(" IG.LB ", " LB ", " USUBJID ");
        Assert.Equal(" IG.LB ", prototype.ItemGroupOid); Assert.Equal(" LB ", prototype.DatasetName); Assert.Equal(" USUBJID ", prototype.KeyVariables);
        var empty = new Prototype(null, null, null);
        Assert.Null(empty.ItemGroupOid); Assert.Null(empty.DatasetName); Assert.Null(empty.KeyVariables);
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void VersionComparersRejectNullVersionsLikeJava(bool ignoreCase, bool nullLeft, bool nullRight)
    {
        var comparer = ignoreCase ? DefineVersion.CaseInsensitiveComparer : DefineVersion.Comparer;
        var version = new DefineVersion(2, 1);
        Assert.Throws<NullReferenceException>(() => comparer.Compare(nullLeft ? null : version, nullRight ? null : version));
    }

    [Fact]
    public void VersionCompareToRejectsNullButStillOrdersNullSuffixesLast()
    {
        var version = new DefineVersion(2, 1);
        Assert.Throws<NullReferenceException>(() => version.CompareTo(null));
        Assert.True(version.CompareTo(new DefineVersion(2, 1, "rc")) > 0);
        Assert.Equal(0, version.CompareTo(new DefineVersion(2, 1)));
        Assert.False(version.Equals(null));
    }

    [Fact]
    public void InheritedRecordSettersKeepBaseReturnsAndUnrestrictedNullableIds()
    {
        Assert.Equal(typeof(ExcelRecord), typeof(ExcelRecord).GetMethod(nameof(ExcelRecord.SetRow))!.ReturnType);
        Assert.Equal(typeof(ExcelRecord), typeof(ExcelRecord).GetMethod(nameof(ExcelRecord.SetSheetName))!.ReturnType);
        Assert.Equal(typeof(MappedBeanModel), typeof(MappedBeanModel).GetMethod(nameof(MappedBeanModel.SetId))!.ReturnType);
        var item = new Item();
        Assert.Same(item, item.SetRow(-1).SetSheetName(" Sheet "));
        Assert.Equal(-1, item.RowNum); Assert.Equal(" Sheet ", item.SheetName);
        foreach (var id in new int?[] { null, -1, 0, int.MaxValue, int.MinValue })
        {
            Assert.Same(item, item.SetId(id)); Assert.Equal(id, item.Id);
        }
        Assert.Same(item, item.SetSheetName(null)); Assert.Null(item.SheetName);
        var document = new Document(); var reference = new DocumentReference();
        Assert.Same(reference, reference.SetDocument(document)); Assert.Same(document, reference.Document);
        Assert.Same(reference, reference.SetDocument(null)); Assert.Null(reference.Document);
        var standard = new Standard().SetType("IG");
        Assert.True(standard.IsImplementationGuide); Assert.False(standard.IsControlledTerminology);
        standard.SetType("CT"); Assert.True(standard.IsControlledTerminology); Assert.False(standard.IsImplementationGuide);
        standard.SetType(" IG "); Assert.False(standard.IsImplementationGuide);
        Assert.Equal("MedDRA", new Pinnacle21.Define.Models.Dictionary().SetDictionary(" MedDRA ").GetDictionary());
    }

    [Theory]
    [InlineData(typeof(CodeList), "SetOid", nameof(CodeList.Oid), true)]
    [InlineData(typeof(CodeList), "SetName", nameof(CodeList.Name), true)]
    [InlineData(typeof(CodeList), "SetDataType", nameof(CodeList.DataType), true)]
    [InlineData(typeof(CodeList), "SetCode", nameof(CodeList.Code), true)]
    [InlineData(typeof(CodeList), "SetDictionary", nameof(CodeList.Dictionary), true)]
    [InlineData(typeof(CodeList), "SetVersion", nameof(CodeList.Version), true)]
    [InlineData(typeof(CodeList), "SetNonStandard", nameof(CodeList.NonStandard), false)]
    [InlineData(typeof(CodeList), "SetStandardOid", nameof(CodeList.StandardOid), false)]
    [InlineData(typeof(CodeList), "SetCommentOid", nameof(CodeList.CommentOid), false)]
    [InlineData(typeof(CodeList), "SetDescription", nameof(CodeList.Description), false)]
    [InlineData(typeof(CodeListItem), "SetCodedValue", nameof(CodeListItem.CodedValue), true)]
    [InlineData(typeof(CodeListItem), "SetDecodedValue", nameof(CodeListItem.DecodedValue), true)]
    [InlineData(typeof(CodeListItem), "SetLanguage", nameof(CodeListItem.Language), true)]
    [InlineData(typeof(CodeListItem), "SetCode", nameof(CodeListItem.Code), true)]
    [InlineData(typeof(CodeListItem), "SetPreferredTerm", nameof(CodeListItem.PreferredTerm), true)]
    [InlineData(typeof(CodeListItem), "SetDefinition", nameof(CodeListItem.Definition), true)]
    [InlineData(typeof(CodeListItem), "SetOrder", nameof(CodeListItem.Order), true)]
    [InlineData(typeof(CodeListItem), "SetExtendedValue", nameof(CodeListItem.ExtendedValue), false)]
    public void CodelistStringSettersExposeFluentJavaApisAndPreserveTrimSemantics(Type type, string method, string property, bool trim)
    {
        var setter = type.GetMethod(method, [typeof(string)]);
        Assert.NotNull(setter); Assert.Equal(type, setter.ReturnType);
        var getter = type.GetProperty(property)!;
        var model = Activator.CreateInstance(type)!;
        const string text = "\u001f Value \u001f";
        Assert.Same(model, setter.Invoke(model, [text]));
        Assert.Equal(trim ? "Value" : text, getter.GetValue(model));
        Assert.Same(model, setter.Invoke(model, ["\u2003Value\u2003"]));
        Assert.Equal("\u2003Value\u2003", getter.GetValue(model));
        Assert.Same(model, setter.Invoke(model, [null])); Assert.Null(getter.GetValue(model));
    }

    [Theory]
    [InlineData("SetIsExtensible", nameof(CodeList.IsExtensible))]
    [InlineData("SetIsExternal", nameof(CodeList.IsExternal))]
    public void CodelistBooleanSettersExposeFluentOverloads(string method, string property)
    {
        var setter = typeof(CodeList).GetMethod(method, [typeof(bool)]);
        Assert.NotNull(setter); Assert.Equal(typeof(CodeList), setter.ReturnType);
        var getter = typeof(CodeList).GetProperty(property)!;
        var list = new CodeList();
        Assert.Same(list, setter.Invoke(list, [true])); Assert.Equal(true, getter.GetValue(list));
        Assert.Same(list, setter.Invoke(list, [false])); Assert.Equal(false, getter.GetValue(list));
    }

    [Fact]
    public void TerminologySettersKeepAnnotationsAndSharedNullableSynonymLists()
    {
        foreach (var method in new[] { "SetPreferredTerm", "SetDefinition", "SetSynonyms" })
        {
            var setter = typeof(CodeListItem).GetMethod(method);
            Assert.NotNull(setter);
            Assert.True(Attribute.IsDefined(setter, typeof(Pinnacle21.Define.Models.Annotations.TerminologyAttribute)));
        }
        var synonymsSetter = typeof(CodeListItem).GetMethod("SetSynonyms", [typeof(IReadOnlyList<string>)]);
        Assert.NotNull(synonymsSetter); Assert.Equal(typeof(CodeListItem), synonymsSetter.ReturnType);
        var term = new CodeListItem(); Assert.Null(term.Synonyms);
        Assert.Same(term, synonymsSetter.Invoke(term, [null])); Assert.Empty(term.Synonyms!);
        var synonyms = new List<string> { " First " };
        Assert.Same(term, synonymsSetter.Invoke(term, [synonyms])); Assert.Same(synonyms, term.Synonyms);
        synonyms.Add("Second"); Assert.Equal(new[] { " First ", "Second" }, term.Synonyms);
    }

    [Fact]
    public void CodelistSetterChainsPreserveRawFlagsAndTermIndexIdentity()
    {
        var list = new CodeList().SetOid(" CL.TEST ").SetName(" Test ").SetIsExternal(true).SetIsExtensible(true).SetNonStandard("Yes");
        Assert.Equal("CL.TEST", list.Oid); Assert.Equal("Test", list.Name);
        Assert.True(list.IsExternal); Assert.True(list.IsExtensible); Assert.True(list.IsNonStandard);
        Assert.Same(list, list.SetIsExtensible(" Ye\u017F ").SetIsExternal(false).SetNonStandard(" Yes "));
        Assert.False(list.IsExtensible); Assert.False(list.IsExternal); Assert.False(list.IsNonStandard);
        Assert.Same(list, list.SetIsExtensible("Ye\u017F").SetNonStandard(false));
        Assert.True(list.IsExtensible); Assert.Null(list.NonStandard);
        var synonyms = new List<string> { " Term " };
        var term = new CodeListItem().SetCodedValue(" A ").SetDecodedValue(" First ").SetSynonyms(synonyms);
        list.Put(term); term.SetCodedValue(" B ").SetDecodedValue(" Second ");
        Assert.Same(term, list.GetItem("A")); Assert.Null(list.GetItem("B"));
        Assert.Equal("Second", list.GetItem("A")!.DecodedValue); Assert.Same(synonyms, term.Synonyms);
        term.SetSynonyms(null); Assert.Empty(term.Synonyms!); Assert.Single(synonyms);
        Assert.Same(list, list.SetNonStandard((string?)null)); Assert.False(list.IsNonStandard);
    }

    [Theory]
    [InlineData("SetOid", nameof(Item.Oid), false)]
    [InlineData("SetOrder", nameof(Item.Order), true)]
    [InlineData("SetName", nameof(Item.Name), true)]
    [InlineData("SetLabel", nameof(Item.Label), true)]
    [InlineData("SetDataType", nameof(Item.DataType), true)]
    [InlineData("SetLength", nameof(Item.Length), true)]
    [InlineData("SetSignificantDigits", nameof(Item.SignificantDigits), true)]
    [InlineData("SetFormat", nameof(Item.Format), true)]
    [InlineData("SetCodeListOid", nameof(Item.CodeListOid), true)]
    [InlineData("SetDictionaryOid", nameof(Item.DictionaryOid), true)]
    [InlineData("SetValueListOid", nameof(Item.ValueListOid), true)]
    [InlineData("SetOrigin", nameof(Item.Origin), true)]
    [InlineData("SetSource", nameof(Item.Source), false)]
    [InlineData("SetPages", nameof(Item.Pages), true)]
    [InlineData("SetFirstPage", nameof(Item.FirstPage), false)]
    [InlineData("SetLastPage", nameof(Item.LastPage), false)]
    [InlineData("SetMethodOid", nameof(Item.MethodOid), true)]
    [InlineData("SetPredecessor", nameof(Item.Predecessor), true)]
    [InlineData("SetRole", nameof(Item.Role), true)]
    [InlineData("SetMandatory", nameof(Item.Mandatory), true)]
    [InlineData("SetCommentOid", nameof(Item.CommentOid), true)]
    [InlineData("SetWhereClauseOid", nameof(Item.WhereClauseOid), true)]
    [InlineData("SetCore", nameof(Item.Core), true)]
    [InlineData("SetAssignedValue", nameof(Item.AssignedValue), false)]
    [InlineData("SetDeveloperNotes", nameof(Item.DeveloperNotes), false)]
    [InlineData("SetBlinded", nameof(Item.Blinded), false)]
    [InlineData("SetAssignedNull", nameof(Item.AssignedNullString), false)]
    [InlineData("SetNonStandard", nameof(Item.NonStandard), false)]
    [InlineData("SetHasNoData", nameof(Item.HasNoDataString), false)]
    [InlineData("SetDecodedVariableName", nameof(Item.DecodedVariableName), false)]
    public void ItemStringSettersExposeFluentJavaApisAndPreserveTrimSemantics(string method, string property, bool trim)
    {
        var setter = typeof(Item).GetMethod(method, [typeof(string)]);
        Assert.NotNull(setter); Assert.Equal(typeof(Item), setter.ReturnType);
        var getter = typeof(Item).GetProperty(property)!;
        var item = new Item();
        const string text = "\u001f Value \u001f";
        Assert.Same(item, setter.Invoke(item, [text]));
        Assert.Equal(trim ? "Value" : text, getter.GetValue(item));
        Assert.Same(item, setter.Invoke(item, ["\u2003Value\u2003"]));
        Assert.Equal("\u2003Value\u2003", getter.GetValue(item));
        Assert.Same(item, setter.Invoke(item, [null])); Assert.Null(getter.GetValue(item));
    }

    [Fact]
    public void ItemKeySequenceSetterPreservesNullableAndUnrestrictedIntegerValues()
    {
        var setter = typeof(Item).GetMethod("SetKeySequence", [typeof(int?)]);
        Assert.NotNull(setter); Assert.Equal(typeof(Item), setter.ReturnType);
        var item = new Item();
        foreach (var value in new int?[] { null, 0, -1, int.MaxValue, int.MinValue, 2 })
        {
            Assert.Same(item, setter.Invoke(item, [value])); Assert.Equal(value, item.KeySequence);
        }
    }

    [Fact]
    public void ItemCoreAllowedSetterIsFluentAndAcceptsBothBooleanValues()
    {
        var setter = typeof(Item).GetMethod("SetCoreAllowed", [typeof(bool)]);
        Assert.NotNull(setter); Assert.Equal(typeof(Item), setter.ReturnType);
        var item = new Item();
        Assert.Same(item, setter.Invoke(item, [true])); Assert.True(item.IsCoreAllowed);
        Assert.Same(item, setter.Invoke(item, [false])); Assert.False(item.IsCoreAllowed);
    }

    [Fact]
    public void ItemNameOverrideSetterKeepsJavaVoidReturnAndUntrimmedNullableText()
    {
        var setter = typeof(Item).GetMethod("SetNameOverride", [typeof(string)]);
        Assert.NotNull(setter); Assert.Equal(typeof(void), setter.ReturnType);
        var item = new Item();
        Assert.Null(setter.Invoke(item, [" Name "])); Assert.Equal(" Name ", item.NameOverride);
        Assert.Null(setter.Invoke(item, [null])); Assert.Null(item.NameOverride);
    }

    [Fact]
    public void ItemSetterChainsKeepBooleanOverloadsAndExistingNameAndOidIndexes()
    {
        var item = new Item().SetOid("IT.LB.ALT").SetName(" ALT ").SetOrder(" 1 ").SetAssignedNull("Ye\u017F").SetNonStandard("Yes").SetHasNoData("Yes");
        Assert.Equal("ALT", item.Name); Assert.Equal("1", item.Order);
        Assert.True(item.IsAssignedNull); Assert.True(item.IsNonStandard); Assert.True(item.HasNoData);
        Assert.Same(item, item.SetAssignedNull(false).SetNonStandard(false).SetHasNoData(false));
        Assert.Equal("No", item.AssignedNullString); Assert.Null(item.NonStandard); Assert.Null(item.HasNoDataString);
        Assert.Same(item, item.SetAssignedNull(true).SetNonStandard(" Yes ").SetHasNoData("yes"));
        Assert.True(item.IsAssignedNull); Assert.False(item.IsNonStandard); Assert.False(item.HasNoData);
        var group = new ItemGroup(); group.Add(item);
        item.SetName(" AST ").SetOid("IT.LB.AST");
        Assert.Same(item, group.GetItem("ALT")); Assert.Null(group.GetItem("AST"));
        Assert.Same(item, group.GetItemByOid("IT.LB.ALT")); Assert.Null(group.GetItemByOid("IT.LB.AST"));
        item.SetNameOverride(" Display name "); Assert.Equal(" Display name ", item.NameOverride);
        Assert.Same(item, item.SetAssignedNull((string?)null)); Assert.False(item.IsAssignedNull);
    }

    [Theory]
    [InlineData("SetOid", nameof(ItemGroup.Oid), true)]
    [InlineData("SetName", nameof(ItemGroup.Name), true)]
    [InlineData("SetDescription", nameof(ItemGroup.Description), true)]
    [InlineData("SetStructure", nameof(ItemGroup.Structure), true)]
    [InlineData("SetDeveloperNotes", nameof(ItemGroup.DeveloperNotes), false)]
    [InlineData("SetCategory", nameof(ItemGroup.Category), true)]
    [InlineData("SetPurpose", nameof(ItemGroup.Purpose), true)]
    [InlineData("SetIsRepeating", nameof(ItemGroup.IsRepeating), true)]
    [InlineData("SetIsReferenceData", nameof(ItemGroup.IsReferenceData), true)]
    [InlineData("SetCommentOid", nameof(ItemGroup.CommentOid), true)]
    [InlineData("SetNonStandard", nameof(ItemGroup.NonStandard), false)]
    [InlineData("SetStandardOid", nameof(ItemGroup.StandardOid), false)]
    [InlineData("SetHasNoData", nameof(ItemGroup.HasNoDataString), false)]
    [InlineData("SetFilename", nameof(ItemGroup.Filename), false)]
    [InlineData("SetFileFormat", nameof(ItemGroup.FileFormat), false)]
    [InlineData("SetFileFormatOptions", nameof(ItemGroup.FileFormatOptions), false)]
    public void DatasetStringSettersExposeFluentJavaApisAndPreserveTrimSemantics(string method, string property, bool trim)
    {
        var setter = typeof(ItemGroup).GetMethod(method, [typeof(string)]);
        Assert.NotNull(setter); Assert.Equal(typeof(ItemGroup), setter.ReturnType);
        var getter = typeof(ItemGroup).GetProperty(property)!;
        var group = new ItemGroup();
        const string text = "\u001f Value \u001f";
        Assert.Same(group, setter.Invoke(group, [text]));
        Assert.Equal(trim ? "Value" : text, getter.GetValue(group));
        Assert.Same(group, setter.Invoke(group, ["\u2003Value\u2003"]));
        Assert.Equal("\u2003Value\u2003", getter.GetValue(group));
        Assert.Same(group, setter.Invoke(group, [null])); Assert.Null(getter.GetValue(group));
    }

    [Fact]
    public void DatasetSetterChainsRetainRawFlagsAndExistingLookupKeys()
    {
        var group = new ItemGroup().SetOid(" IG.LB ").SetName(" LB ").SetNonStandard("Yes").SetHasNoData("Yes");
        Assert.Equal("IG.LB", group.Oid); Assert.Equal("LB", group.Name);
        Assert.True(group.IsNonStandard); Assert.True(group.HasNoData);
        Assert.Same(group, group.SetNonStandard(" Yes ").SetHasNoData("yes"));
        Assert.False(group.IsNonStandard); Assert.False(group.HasNoData);
        Assert.Equal(" Yes ", group.NonStandard); Assert.Equal("yes", group.HasNoDataString);
        Assert.Same(group, group.SetNonStandard(true).SetHasNoData(false));
        Assert.True(group.IsNonStandard); Assert.Null(group.HasNoDataString);
        Assert.Same(group, group.SetNonStandard((string?)null).SetHasNoData((string?)null));
        Assert.Null(group.NonStandard); Assert.Null(group.HasNoDataString);
        var study = new Study(); study.SetItemGroup(group);
        group.SetName(" NEW ");
        Assert.Same(group, study.GetItemGroup("LB")); Assert.Null(study.GetItemGroup("NEW"));
        Assert.Equal("NEW", group.Name);
    }

    [Fact]
    public void StandardNameSetsRejectMutationAndPreserveJavaNullSingletons()
    {
        foreach (var metadata in new[] { DefineMetadata.V1, DefineMetadata.V2, DefineMetadata.V2_1 })
        {
            var standards = metadata.Standards;
            foreach (var names in new[] { standards.SdtmNames(), standards.AdamNames(), standards.SendNames(), standards.BimoNames() })
            {
                var set = Assert.IsAssignableFrom<ISet<string>>(names);
                Assert.True(set.IsReadOnly);
                Assert.Throws<NotSupportedException>(() => set.Add("Changed"));
                Assert.Throws<NotSupportedException>(set.Clear);
            }
            Assert.DoesNotContain(null!, standards.SendNames());
        }
        IDefineStandards nullable = new NullableStandardNames();
        Assert.Null(Assert.Single(nullable.SdtmNames()));
        Assert.Null(Assert.Single(nullable.AdamNames()));
        Assert.True(nullable.IsSdtm(null)); Assert.True(nullable.IsAdam(null));
        Assert.False(nullable.IsSdtm("")); Assert.False(nullable.IsAdam(""));
        Assert.Empty(nullable.SendNames()); Assert.False(nullable.IsSend(null));
        IDefineStandards empty = new NullableStandardNames { Name = "" };
        Assert.False(empty.IsSdtm(null)); Assert.False(empty.IsAdam(null));
        Assert.True(empty.IsSdtm("")); Assert.True(empty.IsAdam(""));
    }

    private sealed class NullableStandardNames : IDefineStandards
    {
        public string? Name { get; init; }
        public string? Sdtm() => Name;
        public string? Adam() => Name;
        public string? Send() => null;
        public string? SendAr() => null;
        public string? SendDart() => null;
        public string? SendGenetox() => null;
    }

    [Fact]
    public void StandardVersionMapsKeepNullNamesAndJavaOverwriteOrder()
    {
        IDefineStandards nullable = new NullableStandardNames();
        var map = nullable.StandardToVersions();
        Assert.Equal(2, map.Count); Assert.True(map.ContainsKey(null!)); Assert.False(map.ContainsKey(""));
        Assert.Equal(new[] { "1.0", "1.1", "1.2", "1.3" }, map[null!]);
        Assert.True(nullable.HasStandard(null)); Assert.False(nullable.HasStandard(""));
        Assert.True(nullable.HasStandardVersion(null, "1.3")); Assert.False(nullable.HasStandardVersion(null, "3.4"));
        Assert.False(nullable.HasStandardVersion(null, null));

        IDefineStandards empty = new NullableStandardNames { Name = "" };
        var emptyMap = empty.StandardToVersions();
        Assert.Equal(3, emptyMap.Count);
        Assert.Equal(new[] { "3.0", "3.1", "3.1.1" }, emptyMap[null!]);
        Assert.Equal(new[] { "1.0", "1.1", "1.2", "1.3" }, emptyMap[""]);
        Assert.True(empty.HasStandard(null)); Assert.True(empty.HasStandard(""));
        Assert.True(empty.HasStandardVersion(null, "3.1.1")); Assert.False(empty.HasStandardVersion(null, "1.3"));
        Assert.True(empty.HasStandardVersion("", "1.3"));
    }

    [Fact]
    public void StandardVersionNullKeyMapsAreMutableIndependentAndHaveLiveReadOnlyViews()
    {
        IDefineStandards standards = new NullableStandardNames();
        var map = Assert.IsAssignableFrom<IDictionary<string, IReadOnlyCollection<string>>>(standards.StandardToVersions());
        var keys = map.Keys; var values = map.Values;
        Assert.Equal(2, keys.Count); Assert.Contains(null!, keys);
        Assert.True(keys.IsReadOnly); Assert.True(values.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => keys.Add("Changed")); Assert.Throws<NotSupportedException>(values.Clear);
        var versions = new[] { "Custom", "Other" };
        map[null!] = versions; Assert.Same(versions, map[null!]);
        Assert.True(map.TryGetValue(null!, out var found)); Assert.Same(versions, found); Assert.Contains(versions, values);
        var entries = (ICollection<KeyValuePair<string, IReadOnlyCollection<string>>>)map;
        var pair = new KeyValuePair<string, IReadOnlyCollection<string>>(null!, versions);
        Assert.Contains(pair, entries);
        Assert.True(entries.Remove(pair)); Assert.DoesNotContain(null!, keys); Assert.Single(values);
        map.Add(null!, versions); Assert.Contains(null!, keys); Assert.Equal(2, values.Count);
        Assert.Throws<ArgumentException>(() => map.Add(null!, versions));
        var copied = new KeyValuePair<string, IReadOnlyCollection<string>>[map.Count]; entries.CopyTo(copied, 0);
        Assert.Contains(pair, copied); Assert.True(map.Remove(null!)); Assert.False(map.Remove(null!));
        Assert.True(standards.HasStandardVersion(null, "1.3"));
        map.Clear(); Assert.Empty(keys); Assert.Empty(values); Assert.Empty(map);
        Assert.Equal(2, standards.StandardToVersions().Count);
    }

    [Fact]
    public void StandardVersionQueriesHonorOverriddenMapsAndNullableVersions()
    {
        IDefineStandards standards = new CustomVersionMap();
        Assert.False(standards.HasStandard(null)); Assert.True(standards.HasStandard(""));
        Assert.True(standards.HasStandardVersion("", null)); Assert.True(standards.HasStandardVersion("", "1.0"));
        Assert.False(standards.HasStandardVersion(null, "1.0")); Assert.False(standards.HasStandardVersion("missing", null));
    }

    private sealed class CustomVersionMap : IDefineStandards
    {
        public string? Sdtm() => "SDTM";
        public string? Send() => "SEND";
        public string? Adam() => "ADAM";
        public string? SendAr() => null;
        public string? SendDart() => null;
        public string? SendGenetox() => null;
        public IReadOnlyDictionary<string, IReadOnlyCollection<string>> StandardToVersions() => new Dictionary<string, IReadOnlyCollection<string>> { [""] = new string[] { null!, "1.0" } };
    }

    [Fact]
    public void StandardVersionMapsKeepTheFinalNullBimoNameAndMutableVersionSet()
    {
        IDefineStandards standards = new NullBimoStandardNames();
        var map = standards.StandardToVersions();
        Assert.Equal(4, map.Count); Assert.True(map.ContainsKey(null!));
        Assert.Equal(new[] { "1.0", "2.0", "3.0" }, map[null!]);
        var versions = Assert.IsAssignableFrom<ISet<string>>(map[null!]);
        Assert.True(versions.Add("4.0")); Assert.True(versions.Remove("1.0"));
        Assert.Equal(new[] { "2.0", "3.0", "4.0" }, versions);
        Assert.True(standards.HasStandard(null)); Assert.True(standards.HasStandardVersion(null, "1.0"));
        Assert.False(standards.HasStandardVersion(null, "4.0"));
    }

    private sealed class NullBimoStandardNames : IDefineStandards
    {
        public string Bimo() => null!;
        public string? Sdtm() => "SDTM";
        public string? Send() => "SEND";
        public string? Adam() => "ADAM";
        public string? SendAr() => null;
        public string? SendDart() => null;
        public string? SendGenetox() => null;
    }

    [Fact]
    public void StandardVersionMapsContainIndependentOrderedMutableAndReadOnlySets()
    {
        var standards = DefineMetadata.V2.Standards;
        var map = standards.StandardToVersions();
        var versions = Assert.IsAssignableFrom<ISet<string>>(map[standards.Sdtm()!]);
        Assert.False(versions.IsReadOnly);
        Assert.Equal(new[] { "3.1.1", "3.1.2", "3.1.3", "3.2", "3.3", "3.4" }, versions);
        Assert.False(versions.Add("3.2"));
        Assert.True(versions.Remove("3.1.1")); Assert.True(versions.Add("3.1.1"));
        Assert.Equal(new[] { "3.1.2", "3.1.3", "3.2", "3.3", "3.4", "3.1.1" }, versions);
        Assert.True(standards.HasStandardVersion(standards.Sdtm(), "3.1.1"));
        Assert.Equal("3.1.1", standards.StandardToVersions()[standards.Sdtm()!].First());
        foreach (var name in new[] { standards.SendAr(), standards.SendDart(), standards.SendGenetox() })
        {
            var singleton = Assert.IsAssignableFrom<ISet<string>>(map[name!]);
            Assert.True(singleton.IsReadOnly);
            Assert.Throws<NotSupportedException>(() => singleton.Add("Changed"));
        }
        var mutableMap = Assert.IsAssignableFrom<IDictionary<string, IReadOnlyCollection<string>>>(map);
        mutableMap.Clear();
        Assert.Empty(map); Assert.True(standards.HasStandard(standards.Sdtm()));
        Assert.False(standards.HasStandard(null)); Assert.False(standards.HasStandardVersion(standards.Sdtm(), null));
    }

    [Fact]
    public void OriginSetsKeepLegacyReadOnlyEmptiesAndModernSharedMutableState()
    {
        var legacy = DefineMetadata.V1.Origins;
        Assert.Same(legacy.Sdtm(), legacy.Adam()); Assert.Same(legacy.Adam(), legacy.Send());
        var empty = Assert.IsAssignableFrom<ISet<string>>(legacy.Sdtm());
        Assert.True(empty.IsReadOnly); Assert.Empty(empty);
        Assert.Throws<NotSupportedException>(() => empty.Add("Changed"));
        var modern = DefineMetadata.V2.Origins;
        Assert.Same(modern.Sdtm(), modern.Adam());
        var shared = Assert.IsAssignableFrom<ISet<string>>(modern.Sdtm());
        Assert.False(shared.IsReadOnly);
        try
        {
            Assert.True(shared.Add("Regression origin"));
            Assert.Contains("Regression origin", modern.Adam());
        }
        finally { shared.Remove("Regression origin"); }
        Assert.NotSame(DefineMetadata.V2_1.Origins.Sdtm(), DefineMetadata.V2_1.Origins.Adam());
    }

    [Theory]
    [InlineData("Adam", false)]
    [InlineData("Adam", true)]
    [InlineData("Sdtm", false)]
    [InlineData("Sdtm", true)]
    public void ClassInterfacesExposeJavaDefaultMethodsForBothOverloads(string name, bool hasVersion)
    {
        var method = typeof(IDefineClasses).GetMethod(name, hasVersion ? [typeof(string)] : Type.EmptyTypes);
        Assert.NotNull(method); Assert.False(method.IsAbstract);
    }

    [Fact]
    public void StandardInterfacesExposeSharedReadOnlyOrderedNameGetters()
    {
        var property = typeof(IDefineStandards).GetProperty("StandardNameGetters", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        Assert.NotNull(property);
        var getters = Assert.IsAssignableFrom<IReadOnlyList<Func<IDefineStandards, string?>>>(property.GetValue(null));
        Assert.Same(getters, property.GetValue(null)); Assert.Equal(7, getters.Count);
        Assert.Equal(new[] { "CDISC SDTM", "CDISC SEND", "CDISC ADaM", null, null, null, "BIMO" }, getters.Select(getter => getter(DefineMetadata.V1.Standards)));
        Assert.Equal(new[] { "SDTMIG", "SENDIG", "ADaMIG", "SENDIG-AR", "SENDIG-DART", "SENDIG-GENETOX", "BIMO" }, getters.Select(getter => getter(DefineMetadata.V2_1.Standards)));
        var list = Assert.IsAssignableFrom<IList<Func<IDefineStandards, string?>>>(getters);
        Assert.True(list.IsReadOnly); Assert.Throws<NotSupportedException>(list.Clear);
        Assert.Throws<NotSupportedException>(() => list[0] = _ => "Changed");
        Assert.Null(getters[0](new NullableStandardNames()));
        Assert.Equal("", getters[0](new NullableStandardNames { Name = "" }));
    }

    [Fact]
    public void StandardInterfacesExposeJavaStaticDefineVersionLookup()
    {
        var method = typeof(IDefineStandards).GetMethod("FindDefineVersion", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method); Assert.Equal(typeof(DefineMetadata), method.ReturnType);
        foreach (var name in new string?[] { "CDISC SDTM", "SDTM-IG", "SDTMIG", "BIMO", "", "unknown", null })
        {
            Assert.Same(DefineMetadata.FindByStandardName(name), method.Invoke(null, [name]));
        }
    }

    [Fact]
    public void ClassInterfaceDefaultsWorkWithoutImplementationsAndDispatchToOverrides()
    {
        IDefineClasses defaults = new DefaultClassMethods();
        Assert.Equal(11, defaults.Adam().Count); Assert.Equal(6, defaults.Adam("1.0").Count);
        Assert.Equal(11, defaults.Adam(null).Count); Assert.Equal(8, defaults.Sdtm().Count); Assert.Equal(8, defaults.Sdtm("ignored").Count);
        var snapshot = Assert.IsAssignableFrom<ISet<string>>(defaults.Adam()); snapshot.Clear();
        Assert.Equal(11, defaults.Adam().Count);

        var custom = new OverriddenClassMethods(); IDefineClasses methods = custom;
        Assert.Same(custom.AdamValues, methods.Adam("1.0"));
        Assert.Equal(new[] { "Custom" }, custom.AdamValues);
        Assert.Same(custom.AdamValues, methods.Adam("1.1"));
        Assert.Same(custom.SdtmValues, methods.Sdtm("ignored"));
        Assert.Same(custom.SdtmValues, methods.Sdtm(null));
        Assert.Equal(2, custom.AdamCalls); Assert.Equal(2, custom.SdtmCalls);
    }

    private sealed class DefaultClassMethods : IDefineClasses { }
    private sealed class OverriddenClassMethods : IDefineClasses
    {
        public HashSet<string> AdamValues { get; } = ["Custom", DefineClasses.OccurrenceDataStructure, DefineClasses.ReferenceDataStructure, DefineClasses.DeviceLevelAnalysisDataset, DefineClasses.MedicalDeviceBasicDataStructure, DefineClasses.MedicalDeviceOccurrenceDataStructure];
        public HashSet<string> SdtmValues { get; } = ["Custom SDTM"];
        public int AdamCalls { get; private set; }
        public int SdtmCalls { get; private set; }
        public IReadOnlySet<string> Adam() { AdamCalls++; return AdamValues; }
        public IReadOnlySet<string> Sdtm() { SdtmCalls++; return SdtmValues; }
    }

    [Fact]
    public void ClassesAndXPathNamespacesReturnMutableIndependentSnapshots()
    {
        var metadata = DefineMetadata.V2;
        var classes = Assert.IsAssignableFrom<ISet<string>>(metadata.Classes.Adam("1.0"));
        Assert.False(classes.IsReadOnly); Assert.Equal(6, classes.Count);
        classes.Clear();
        Assert.Equal(6, metadata.Classes.Adam("1.0").Count);
        Assert.Equal(11, metadata.Classes.Adam().Count);
        var namespaces = Assert.IsAssignableFrom<IDictionary<string, string>>(metadata.Namespaces.XPathNamespaces());
        Assert.Equal(8, namespaces.Count); Assert.DoesNotContain("xlink", namespaces.Keys);
        namespaces["def"] = "urn:changed"; namespaces.Clear();
        Assert.Equal(metadata.Namespaces.DefUri, metadata.Namespaces.XPathNamespaces()["def"]);
    }

    [Fact]
    public void ParsesPaddedVersionsAndDetectsDefineXml()
    {
        Assert.Equal(new DefineVersion(2, 1, 0), DefineVersion.Parse("2.1", 3));
        Assert.Equal(DefineMetadata.V2_1, DefineMetadata.Parse("2.1"));
        Assert.Null(DefineMetadata.Parse("9"));
        Assert.Null(DefineVersion.Parse(" 2.1"));
        Assert.Null(DefineVersion.Parse("2.1 "));
        Assert.Equal("\u2003suffix\u2003", new DefineVersion(2, 1, "\u2003suffix\u2003").Suffix);
        Assert.Equal("suffix", new DefineVersion(2, 1, "\u001fsuffix\u001f").Suffix);
        Assert.True(Item.ByOrderComparer.Compare(new Item { Order = "1" }, new Item { Order = "invalid" }) < 0);
        Assert.True(Item.ByOrderComparer.Compare(new Item { Order = null }, new Item { Order = "2" }) > 0);
        Assert.Equal("SDTMIG", DefineMetadata.TranslateStandardName("SDTM-IG", DefineMetadata.V2, DefineMetadata.V2_1));
        Assert.Equal("SEND-IG-AR", DefineMetadata.TranslateStandardName("SEND-IG-AR", DefineMetadata.V2, DefineMetadata.V1));
        Assert.Equal(DefineMetadata.V2_1, DefineMetadata.FindByStandardName("ADaMIG"));
        Assert.Equal(DefineMetadata.V2, DefineMetadata.FindByStandardName("not-a-standard"));
        Assert.Contains("OCCURRENCE DATA STRUCTURE", DefineClasses.Adam("1.1"));
        Assert.DoesNotContain("OCCURRENCE DATA STRUCTURE", DefineClasses.Adam("1.0"));

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("""
            <?xml version="1.0" encoding="UTF-8"?>
            <ODM xmlns:def="http://www.cdisc.org/ns/def/v2.1" def:DefineVersion="2.1.0"/>
            """));
        Assert.Equal(DefineMetadata.V2_1, DefineMetadata.ParseVersion(stream));
    }

    [Fact]
    public void VersionDetectionMatchesJavaBufferAndAsciiNonDigits()
    {
        var padded = Encoding.UTF8.GetBytes(new string(' ', 320) + "<ODM xmlns:def=\"http://www.cdisc.org/ns/def/v2.1\" def:DefineVersion=\"2.1.0\"/>");
        Assert.Equal(DefineMetadata.V2_1, DefineMetadata.ParseVersion(new MemoryStream(padded)));
        // A 17-byte read never reassembles DefineVersion once unread buffer bytes are decoded.
        Assert.Equal(DefineMetadata.V2, DefineMetadata.ParseVersion(new ShortReadStream(padded)));
        Assert.Equal(DefineMetadata.V2_1, DefineMetadata.ParseVersion(new MemoryStream(Encoding.UTF8.GetBytes("<ODM def:DefineVersion=\"2.1\uFF10\"/>"))));
        Assert.Equal(DefineMetadata.V2, DefineMetadata.ParseVersion(new MemoryStream(Encoding.UTF8.GetBytes("<ODM xmlns:def=\"http://www.cdisc.org/ns/def/v2.1\" def:DefineVersion=\"2.\u0661\"/>"))));
        Assert.Equal(DefineMetadata.V2_1, DefineMetadata.ParseVersion(new MemoryStream(Encoding.UTF8.GetBytes("<ODM xmlns:def=\"http://www.cdisc.org/ns/def/v2.1\" def:DefineVersion\u00A0=\"1.0\"/>"))));
        Assert.Equal(DefineMetadata.V2, DefineMetadata.ParseVersion(new MemoryStream(Encoding.UTF8.GetBytes("<ODM xmlns:def=\"http://www.cdisc.org/ns/def/v2.0\" def:Define\u212Aersion=\"1.0\"/>"))));
        Assert.Equal(DefineMetadata.V2_1, DefineMetadata.ParseVersion(new MemoryStream(Encoding.UTF8.GetBytes("<ODM xmlns:def=\"http://www.cdisc.org/ns/def/v2.1\" def:DefineVer\u017Fion=\"1.0\"/>"))));
        Assert.Equal(DefineMetadata.V1, DefineMetadata.ParseVersion(new MemoryStream(Encoding.UTF8.GetBytes("<ODM def:deFINEvERsION=\"1.0\"/>"))));
        Assert.Equal(DefineMetadata.V1, DefineMetadata.ParseVersion(new MemoryStream(Encoding.UTF8.GetBytes("<ODM def:DefineVersion\u000B=\"1.0\"/>"))));
    }

    [Fact]
    public void CaseInsensitiveLiteralsUseJavaCharacterCaseNotOrdinalIgnoreCase()
    {
        Assert.True(new CodeList().SetIsExtensible("Ye\u017F").IsExtensible);
        Assert.True(new CodeList().SetIsExtensible("TRUE").IsExtensible);
        Assert.False(new CodeList().SetIsExtensible("No").IsExtensible);
        Assert.True(new Item { AssignedNullString = "Ye\u017F" }.IsAssignedNull);
        Assert.False(new Item { AssignedNullString = "Ye\u017E" }.IsAssignedNull);
        Assert.Equal(DefineMetadata.V2_1, DefineMetadata.ParseVersion(new MemoryStream(Encoding.UTF8.GetBytes("<ODM xmlns:def=\"http://www.cd\u0130sc.org/ns/def/v2.1\"/>"))));
        Assert.Equal(DefineMetadata.V1, DefineMetadata.ParseVersion(new MemoryStream(Encoding.UTF8.GetBytes("<ODM xmlns:def=\"http://www.cd\u0131sc.org/ns/def/v1.0\"/>"))));
    }

    [Theory]
    [InlineData(typeof(RangeCheck), "SetItemGroupOid", nameof(RangeCheck.ItemGroupOid), true)]
    [InlineData(typeof(RangeCheck), "SetItemOid", nameof(RangeCheck.ItemOid), true)]
    [InlineData(typeof(RangeCheck), "SetComparator", nameof(RangeCheck.Comparator), true)]
    [InlineData(typeof(WhereClause), "SetOid", nameof(WhereClause.Oid), true)]
    [InlineData(typeof(WhereClause), "SetCommentOid", nameof(WhereClause.CommentOid), true)]
    [InlineData(typeof(ValueList), "SetOid", nameof(ValueList.Oid), true)]
    [InlineData(typeof(ValueList), "SetSourceItemGroupName", nameof(ValueList.SourceItemGroupName), false)]
    [InlineData(typeof(ValueList), "SetSourceItemName", nameof(ValueList.SourceItemName), false)]
    public void ValueLevelStringSettersExposeFluentJavaApisAndPreserveTrimSemantics(Type type, string method, string property, bool trim)
    {
        var setter = type.GetMethod(method, [typeof(string)]);
        Assert.NotNull(setter); Assert.Equal(type, setter.ReturnType);
        var getter = type.GetProperty(property)!;
        var model = Activator.CreateInstance(type)!;
        const string text = "\u001f Value \u001f";
        Assert.Same(model, setter.Invoke(model, [text]));
        Assert.Equal(trim ? "Value" : text, getter.GetValue(model));
        Assert.Same(model, setter.Invoke(model, ["\u2003Value\u2003"]));
        Assert.Equal("\u2003Value\u2003", getter.GetValue(model));
        Assert.Same(model, setter.Invoke(model, [null])); Assert.Null(getter.GetValue(model));
    }

    [Fact]
    public void ValueLevelSetterChainsKeepExistingItemIndexesAndRangeCheckIdentity()
    {
        var check = new RangeCheck().SetItemGroupOid(" LB ").SetItemOid(" LBTESTCD ").SetComparator(" EQ ").AddValue(" ALT ");
        Assert.Equal("LB", check.ItemGroupOid); Assert.Equal("LBTESTCD", check.ItemOid); Assert.Equal("EQ", check.Comparator);
        Assert.Equal(" ALT ", check.Value);
        var where = new WhereClause().SetOid(" WC.ALT ").SetCommentOid(" COM.ALT ").Add(check);
        Assert.Equal("WC.ALT", where.Oid); Assert.Equal("COM.ALT", where.CommentOid);
        Assert.Same(check, where.GetRangeCheck(0));
        var item = new Item { Oid = "IT.ALT", WhereClauseOid = "WC.ALT" };
        var list = new ValueList().SetOid(" VL.ALT ").SetSourceItemGroupName(" LB ").SetSourceItemName(" RESULT ").Add(item);
        Assert.Equal("VL.ALT", list.Oid); Assert.Same(item, list.GetItem("WC.ALT"));
        list.SetSourceItemGroupName("LB").SetSourceItemName("RESULT");
        Assert.False(list.HasItem("WC.ALT")); Assert.Null(list.GetItem("WC.ALT"));
        Assert.Same(item, list.GetItemByOid("IT.ALT")); Assert.Same(item, Assert.Single(list.GetItems()));
        list.SetSourceItemGroupName(" LB ").SetSourceItemName(" RESULT ");
        Assert.Same(item, list.GetItem("WC.ALT"));
    }

    [Theory]
    [InlineData("IT.", null, "")]
    [InlineData("IT.", "IT.LB.LBTESTCD", "LB.LBTESTCD")]
    [InlineData("IT.", "it.LB.LBTESTCD", "it.LB.LBTESTCD")]
    [InlineData("IT.", " IT.LB", " IT.LB")]
    [InlineData("IT.", "IT.IT.LB", "IT.LB")]
    [InlineData("", "IT.LB", "IT.LB")]
    [InlineData(null, null, "")]
    public void ParserPrefixRemovalIsOrdinalRemovesOnlyOnePrefixAndShortCircuitsNullValues(string? prefix, string? value, string expected)
    {
        Assert.Equal(expected, Pinnacle21.Define.Parsers.Xml.Util.ParserUtils.SubstringWithPrefix(prefix!, value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("IT.LB")]
    public void ParserPrefixRemovalRejectsNullPrefixesOnlyForNonnullValues(string value)
    {
        Assert.Throws<NullReferenceException>(() => Pinnacle21.Define.Parsers.Xml.Util.ParserUtils.SubstringWithPrefix(null!, value));
    }

    [Theory]
    [InlineData(" 1, 2 ", "3", "4", " 1, 2 ")]
    [InlineData("\u00A0", "3", "4", "\u00A0")]
    [InlineData("\u2003", " 3 ", " 4 ", " 3  -  4 ")]
    [InlineData(null, " 3 ", null, " 3 ")]
    [InlineData("", "3", "\u2003", "3")]
    [InlineData(null, "\u2003", " 4 ", "4")]
    [InlineData(null, null, "\u2003", "\u2003")]
    [InlineData(null, null, "\u001f 4 \u001f", "4")]
    [InlineData(null, null, " \t", null)]
    [InlineData(null, null, null, null)]
    public void ParserPageAggregationPreservesRawPreferredBranchesAndJavaTrimOnLastPageOnly(string? pages, string? first, string? last, string? expected)
    {
        Assert.Equal(expected, Pinnacle21.Define.Parsers.Xml.Util.ParserUtils.AggregatePages(pages, first, last));
        var item = new Item { Pages = pages, FirstPage = first, LastPage = last };
        Assert.Equal(Pinnacle21.Define.Parsers.Xml.Util.ParserUtils.AggregatePages(item.Pages, first, last), item.AnyPages);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    public void TemplatePriorityMatchesJavaLowercaseSuffixChecksAndPreservesInputOrderAndNullText(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var ordinary = new RangeCheck { ItemOid = "LBTE\u017FTCD" }.AddValue("A");
            var test = new RangeCheck { ItemGroupOid = "LB", ItemOid = "lbtestcd", Comparator = "EQ" }.AddValue("B");
            var qualifier = new RangeCheck { ItemGroupOid = "SUPPLB", ItemOid = "qnam", Comparator = "EQ" }.AddValues(["C", "D"]);
            var empty = new RangeCheck { ItemGroupOid = "LB", ItemOid = "LBSPEC", Comparator = "IN" };
            var ignored = new RangeCheck { Comparator = "EQ" }.AddValue("unused");
            RangeCheck[] checks = [ordinary, test, qualifier, empty, ignored];
            Assert.Equal("SUPPLB.qnam.EQ.LB.lbtestcd.EQ.null.LBTE\u017FTCD.null.LB.LBSPEC.IN.CDBA", Pinnacle21.Define.Util.Templates.GenerateWhereClauseOid(checks));
            const string expected = "SUPPLB.qnam.EQ. (C, D)  AND LB.lbtestcd.EQ.B AND null.LBTE\u017FTCD.null.A AND LB.LBSPEC.IN.";
            Assert.Equal(expected, Pinnacle21.Define.Util.Templates.GenerateWhereClauseString(checks));
            Assert.Equal(expected, new WhereClause().Add(ordinary).Add(test).Add(qualifier).Add(empty).Add(ignored).ToString());
            Assert.Equal(new[] { ordinary, test, qualifier, empty, ignored }, checks);
            Assert.Equal("", Pinnacle21.Define.Util.Templates.GenerateWhereClauseOid([]));
            Assert.Equal("", Pinnacle21.Define.Util.Templates.GenerateWhereClauseString([ignored]));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void GeneratesWhereClauseOidsInJavaOrderAndKeepsRangeCheckValuesUntrimmed()
    {
        var specimen = new RangeCheck { ItemGroupOid = "LB", ItemOid = "LBSPEC", Comparator = "IN" }.AddValues(["SERUM", "PLASMA"]);
        var test = new RangeCheck { ItemGroupOid = "LB", ItemOid = "LBTESTCD", Comparator = "EQ" }.AddValue("ALT");
        var qualifier = new RangeCheck { ItemGroupOid = "SUPPLB", ItemOid = "QNAM", Comparator = "EQ" }.AddValue("FASTING");
        var ignored = new RangeCheck { ItemGroupOid = "LB", Comparator = "EQ" }.AddValue("unused");
        RangeCheck[] checks = [specimen, test, qualifier, ignored];
        Assert.Equal("SUPPLB.QNAM.EQ.LB.LBTESTCD.EQ.LB.LBSPEC.IN.FASTINGALTSERUMPLASMA", Pinnacle21.Define.Util.Templates.GenerateWhereClauseOid(checks));
        Assert.Equal("SUPPLB.QNAM.EQ.FASTING AND LB.LBTESTCD.EQ.ALT AND LB.LBSPEC.IN. (SERUM, PLASMA) ", Pinnacle21.Define.Util.Templates.GenerateWhereClauseString(checks));
        var values = new RangeCheck().AddValues([" A ", "A,B", " A ", "\t", null]);
        Assert.Equal(new[] { " A ", "A,B", "" }, values.GetValues());
        Assert.Equal(" A , \"A,B\", ", values.Value);
        Assert.Contains(DefineClasses.OccurrenceDataStructure, DefineMetadata.V2.Classes.Adam("1.1"));
        Assert.Equal(new DefineVersion(2, 1, 0), DefineMetadata.V2_1.AsVersion());
        Assert.True(StandardType.NonCdisc.IsStandardOfType("Non-CDISC"));
        Assert.True(StandardType.NonCdisc.IsStandardOfType("OTHER"));
        Assert.False(StandardType.Sdtm.IsStandardOfType("sdtm"));
    }

    [Fact]
    public void ParsesVersion21MetadataValueLevelRulesAndArmReferences()
    {
        var document = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.1" xmlns:arm="http://www.cdisc.org/ns/arm/v1.0" xmlns:val="http://www.opencdisc.org/schema/validator" xmlns:xlink="http://www.w3.org/1999/xlink">
              <Study><GlobalVariables><StudyName> Example </StudyName><StudyDescription> Description </StudyDescription><ProtocolName>P1</ProtocolName></GlobalVariables>
                <MetaDataVersion def:DefineVersion="2.1.0" def:CommentOID="COM.study">
                  <def:leaf ID="LF.acrf" xlink:href="acrf.pdf"><def:title>Annotated CRF</def:title></def:leaf>
                  <def:AnnotatedCRF><def:DocumentRef leafID="LF.acrf"/></def:AnnotatedCRF>
                  <def:CommentDef OID="COM.study"><Description><TranslatedText xml:lang="en">Study comment</TranslatedText></Description></def:CommentDef>
                  <MethodDef OID="MT.derive" Name="Derive" Type="Computation"><Description><TranslatedText xml:lang="en">Derivation</TranslatedText></Description><FormalExpression Context="SAS">x=1;</FormalExpression></MethodDef>
                  <CodeList OID="CL.sex" Name="Sex" DataType="text" def:StandardOID="STD.ct" def:CommentOID="COM.study"><CodeListItem CodedValue="M" OrderNumber="1"><Decode><TranslatedText xml:lang="en">Male</TranslatedText></Decode><Alias Name="C20197"/></CodeListItem></CodeList>
                  <CodeList OID="CL.meddra" Name="Dictionary" DataType="text"><ExternalCodeList Dictionary="MedDRA" Version="27.1"/></CodeList>
                  <ItemDef OID="IT.AD.AVAL" Name="AVAL" DataType="float" Length="8" def:CommentOID="COM.study"><Description><TranslatedText>Analysis Value</TranslatedText></Description><def:Origin Type="Predecessor" Source="Sponsor"><Description><TranslatedText>LB.LBSTRESN</TranslatedText></Description><def:DocumentRef leafID="LF.acrf"><def:PDFPageRef FirstPage="4" LastPage="6"/></def:DocumentRef></def:Origin><def:ValueListRef ValueListOID="VL.AVAL"/></ItemDef>
                  <ItemDef OID="IT.AD.PARAMCD" Name="PARAMCD" DataType="text" Length="8"><CodeListRef CodeListOID="CL.sex"/></ItemDef>
                  <ItemDef OID="IT.AD.AVAL.ALT" Name="ALT" DataType="float" Length="8"><CodeListRef CodeListOID="CL.meddra"/></ItemDef>
                  <ItemGroupDef OID="IG.AD" Name="AD" Repeating="Yes" def:StandardOID="STD.ig" def:HasNoData="No"><Description><TranslatedText>Analysis</TranslatedText></Description><def:Class Name="BASIC DATA STRUCTURE"><def:SubClass Name="Laboratory"/></def:Class><ItemRef ItemOID="IT.AD.AVAL" OrderNumber="2" Mandatory="Yes" MethodOID="MT.derive" def:IsNonStandard="Yes"/><ItemRef ItemOID="IT.AD.PARAMCD" OrderNumber="1" KeySequence="1" Mandatory="Yes" RoleCodeListOID="CL.roles"/><val:ValidationRuleRef RuleID="CUSTOM" Active="No"/></ItemGroupDef>
                  <def:WhereClauseDef OID="WC.alt" def:CommentOID="COM.study"><RangeCheck Comparator="EQ" def:ItemOID="IT.AD.PARAMCD"><CheckValue>ALT</CheckValue></RangeCheck></def:WhereClauseDef>
                  <def:ValueListDef OID="VL.AVAL"><ItemRef ItemOID="IT.AD.AVAL.ALT" Mandatory="Yes" OrderNumber="1"><def:WhereClauseRef WhereClauseOID="WC.alt"/></ItemRef></def:ValueListDef>
                  <def:Standards><def:Standard OID="STD.ig" Name="ADaMIG" Type="IG" Version="1.3"/><def:Standard OID="STD.ct" Name="CDISC/NCI" Type="CT" Version="2024-03-29"/></def:Standards>
                  <val:Properties><val:Property Name="custom" Value="enabled"/></val:Properties><val:ValidationRules><val:Range ID="CUSTOM" Message="Invalid" IgnoreContext="Yes" IsMetadata="Yes" Min="1"/></val:ValidationRules>
                  <arm:AnalysisResultDisplays><arm:ResultDisplay OID="RD.table1" Name="Table 1"><Description><TranslatedText xml:lang="en">Display</TranslatedText></Description><def:DocumentRef leafID="LF.acrf"><def:PDFPageRef FirstPage="4" LastPage="6"/></def:DocumentRef><arm:AnalysisResult OID="AR.alt" ParameterOID="IT.AD.PARAMCD" AnalysisReason="Pre-specified" AnalysisPurpose="Primary"><Description><TranslatedText>ALT result</TranslatedText></Description><arm:AnalysisDatasets def:CommentOID="COM.study"><arm:AnalysisDataset ItemGroupOID="IG.AD"><def:WhereClauseRef WhereClauseOID="WC.alt"/><arm:AnalysisVariable ItemOID="IT.AD.AVAL"/></arm:AnalysisDataset></arm:AnalysisDatasets><arm:Documentation><Description><TranslatedText>Documentation</TranslatedText></Description><def:DocumentRef leafID="LF.acrf"/></arm:Documentation><arm:ProgrammingCode Context="SAS"><arm:Code>proc means;</arm:Code><def:DocumentRef leafID="LF.acrf"/></arm:ProgrammingCode></arm:AnalysisResult></arm:ResultDisplay></arm:AnalysisResultDisplays>
                </MetaDataVersion>
              </Study>
            </ODM>
            """);
        var study = new XMLParser(document, true).Parse();
        Assert.Same(DefineMetadata.V2_1, study.DefineMetadata);
        Assert.Equal("Example", study.Name);
        Assert.Equal("2.1.0", study.DefineVersion);
        Assert.Equal("study", study.CommentOid);
        Assert.Equal("enabled", study.GetProperty("custom"));
        Assert.True(study.IsAdam);
        Assert.Equal("en", study.Language);
        Assert.Single(study.GetAnnotatedCrfs());
        var group = Assert.Single(study.GetItemGroups());
        Assert.Equal("ig", group.StandardOid);
        Assert.Equal("BASIC DATA STRUCTURE", group.Category);
        Assert.Equal(new[] { "Laboratory" }, group.Subcategories);
        Assert.Equal("PARAMCD", group.JoinedKeyVariables);
        Assert.Contains("roles", study.RoleCodelistOids);
        Assert.False(Assert.Single(group.GetRuleRefs()).IsActive);
        var item = study.GetItem("AD", "AVAL")!;
        Assert.Equal("derive", item.MethodOid);
        Assert.Equal("Sponsor", item.Source);
        Assert.Equal("LB.LBSTRESN", item.Predecessor);
        Assert.Equal("4 - 6", item.AnyPages);
        Assert.True(item.IsNonStandard);
        Assert.Equal("AD.AVAL", item.ValueListOid);
        Assert.Equal("x=1;", study.GetMethod("derive")!.ExpressionCode);
        Assert.Equal("Male", study.GetCodeList("sex")!.GetItem("M")!.DecodedValue);
        Assert.Equal("C20197", study.GetCodeList("sex")!.GetItem("M")!.Code);
        Assert.Equal("MedDRA", study.GetDictionary("meddra")!.DictionaryName);
        var listItem = Assert.Single(study.GetValueList("AD", "AVAL")!.GetItems());
        Assert.Equal("meddra", listItem.DictionaryOid);
        Assert.Null(listItem.Role);
        Assert.Equal("AVAL.AD.PARAMCD.EQ.ALT", listItem.Name);
        var result = Assert.Single(study.GetAnalysisResults());
        Assert.Equal("AD", result.ParamcdDataset);
        Assert.Equal("AD.PARAMCD", result.ParameterOid);
        Assert.Same(study.GetComment("study"), result.AnalysisDatasets!.Comment);
        var dataset = Assert.Single(result.AnalysisDatasets.GetDatasets());
        Assert.Same(group, dataset.ItemGroup);
        Assert.Same(item, Assert.Single(dataset.GetAnalysisVariables()).Item);
        Assert.Same(study.GetWhereClause(listItem.WhereClauseOid), dataset.WhereClause);
        Assert.Equal("proc means;", result.ProgrammingCode!.Code);
        Assert.Same(study.GetDocument("acrf"), result.ProgrammingCode.DocumentReference!.Document);
        Assert.Equal("4-6", Assert.Single(study.GetResultDisplays()).DocumentReference!.Pages);
        Assert.True(study.GetRule("CUSTOM")!.IgnoringContext);
        Assert.Equal("1", study.GetRule("CUSTOM")!.Properties["Min"]);
        Assert.Empty(new XMLParser(new XDocument(document)).Parse(false).GetAnalysisResults());
    }

    [Fact]
    public void ParsesLegacyDefineOriginsMethodsAndImplicitValueLevelWhereClauses()
    {
        var document = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.2" xmlns:def="http://www.cdisc.org/ns/def/v1.0">
              <Study><GlobalVariables><StudyName>Legacy</StudyName></GlobalVariables><MetaDataVersion def:StandardName="CDISC SDTM" def:StandardVersion="3.1.1">
                <ItemGroupDef OID="IG.LB" Name="LB" def:Label="Laboratory" def:Class="FINDINGS" def:DomainKeys="LBTESTCD"><ItemRef ItemOID="IT.LB.LBTESTCD" Mandatory="Yes"/></ItemGroupDef>
                <ItemDef OID="IT.LB.LBTESTCD" Name="LBTESTCD" DataType="text" def:Label="Test Code" Origin="CRF 10, 11" Comment="Comment" def:ComputationMethodOID="MT.calc"><def:ValueListRef ValueListOID="ValueList.LB.LBTESTCD"/></ItemDef>
                <ItemDef OID="IT.LB.ALT" Name="ALT" DataType="text" def:Label="Alanine"/>
                <def:ValueListDef OID="ValueList.LB.LBTESTCD"><ItemRef ItemOID="IT.LB.ALT" Mandatory="Yes"/></def:ValueListDef>
                <def:ComputationMethod OID="MT.calc">Legacy calculation</def:ComputationMethod>
              </MetaDataVersion></Study>
            </ODM>
            """);
        var study = new XMLParser(document).Parse();
        Assert.Same(DefineMetadata.V1, study.DefineMetadata);
        Assert.Equal("Laboratory", study.GetItemGroup("LB")!.Description);
        var item = study.GetItem("LB", "LBTESTCD")!;
        Assert.Equal("CRF", item.Origin);
        Assert.Equal("10 11", item.Pages);
        Assert.Equal("Test Code", item.Label);
        Assert.Equal("Comment", study.GetComment("LB.LBTESTCD")!.Description);
        Assert.Equal("Algorithm to derive calc", study.GetMethod("calc")!.Name);
        Assert.Equal("Legacy calculation", study.GetMethod("calc")!.Description);
        var value = Assert.Single(study.GetValueLists()).GetItems().Single();
        Assert.Equal("LB.LBTESTCD.EQ.ALT", value.WhereClauseOid);
        Assert.Equal("ALT", Assert.Single(study.GetWhereClause(value.WhereClauseOid)!.GetRangeChecks()).GetValues().Single());
    }

    [Theory]
    [InlineData("http://www.cdisc.org/ns/odm/v1.2", "http://www.cdisc.org/ns/def/v1.0")]
    [InlineData("http://www.cdisc.org/ns/odm/v1.3", "http://www.cdisc.org/ns/def/v2.0")]
    [InlineData("http://www.cdisc.org/ns/odm/v1.3", "http://www.cdisc.org/ns/def/v2.1")]
    public void BodyParserStudyTextsFindIndependentFirstMatchesAcrossGlobalsAndStudies(string odm, string define)
    {
        var study = new XMLParser(XDocument.Parse($"""
            <ODM xmlns="{odm}" xmlns:def="{define}" xmlns:other="urn:other">
              <Study><GlobalVariables><other:StudyName>Wrong name</other:StudyName><other:StudyDescription>Wrong description</other:StudyDescription><other:ProtocolName>Wrong protocol</other:ProtocolName></GlobalVariables><MetaDataVersion StandardName="SDTM" StandardVersion="3.4"/></Study>
              <Study><GlobalVariables><StudyName> First name </StudyName></GlobalVariables><GlobalVariables><StudyDescription/></GlobalVariables><MetaDataVersion StandardName="IGNORED"/></Study>
              <Study><GlobalVariables><StudyName>Ignored</StudyName><StudyDescription>Ignored</StudyDescription><ProtocolName> Protocol <other:nested>ignored</other:nested> tail </ProtocolName></GlobalVariables></Study>
            </ODM>
            """)).Parse(false);
        Assert.Equal("First name", study.Name);
        Assert.Equal("", study.Description);
        Assert.Equal("Protocol  tail", study.Protocol);
        Assert.Equal("SDTM", study.StandardName); Assert.Equal("3.4", study.StandardVersion);
    }

    [Theory]
    [InlineData("http://www.cdisc.org/ns/odm/v1.2", "http://www.cdisc.org/ns/def/v1.0")]
    [InlineData("http://www.cdisc.org/ns/odm/v1.3", "http://www.cdisc.org/ns/def/v2.0")]
    [InlineData("http://www.cdisc.org/ns/odm/v1.3", "http://www.cdisc.org/ns/def/v2.1")]
    public void BodyParserCodeListsUseOdmQualifiedQueriesButLocalExternalFlagAndItemNames(string odm, string define)
    {
        var study = new XMLParser(XDocument.Parse($"""
            <ODM xmlns="{odm}" xmlns:def="{define}" xmlns:other="urn:other"><Study><MetaDataVersion>
              <CodeList OID="CL.list"><other:Alias Name="WRONG"/><Alias Name=" RIGHT "/><other:ExternalCodeList Dictionary="Wrong dictionary"/>
                <other:CodeListItem CodedValue=" A " Rank="1" OrderNumber="2"><other:Decode><TranslatedText>Wrong outer</TranslatedText></other:Decode><Decode><other:TranslatedText>Wrong inner</other:TranslatedText><TranslatedText xml:lang="en"> Correct decode </TranslatedText></Decode><other:Alias Name="WRONG"/><Alias Name=" TERM "/></other:CodeListItem>
              </CodeList>
              <CodeList OID="CL.dictionary"><other:ExternalCodeList Dictionary="Wrong" Version="0"/><ExternalCodeList Dictionary=" MedDRA " Version=" 27.1 "/></CodeList>
            </MetaDataVersion></Study></ODM>
            """)).Parse(false);
        var list = Assert.Single(study.GetCodeLists());
        Assert.Equal("RIGHT", list.Code); Assert.True(list.IsExternal); Assert.Null(list.Dictionary);
        var term = Assert.Single(list.GetCodelistItems());
        Assert.Equal("A", term.CodedValue); Assert.Equal("Correct decode", term.DecodedValue); Assert.Equal("en", term.Language);
        Assert.Equal(DefineMetadata.V1.Namespaces.OdmUri == odm ? "1" : "2", term.Order);
        Assert.Equal(DefineMetadata.V1.Namespaces.OdmUri == odm ? null : "TERM", term.Code);
        var dictionary = Assert.Single(study.GetDictionaries());
        Assert.Equal("dictionary", dictionary.Oid); Assert.Equal("MedDRA", dictionary.DictionaryName); Assert.Equal("27.1", dictionary.Version);
    }

    [Theory]
    [InlineData("http://www.cdisc.org/ns/def/v2.0")]
    [InlineData("http://www.cdisc.org/ns/def/v2.1")]
    public void BodyParserModernDescriptionsUseQualifiedQueriesExceptMethods(string define)
    {
        var study = new XMLParser(XDocument.Parse($"""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="{define}" xmlns:other="urn:other"><Study><MetaDataVersion>
              <def:CommentDef OID="COM.comment"><other:Description><TranslatedText>Wrong outer</TranslatedText></other:Description><Description><other:TranslatedText>Wrong inner</other:TranslatedText><TranslatedText> Correct comment </TranslatedText></Description></def:CommentDef>
              <MethodDef OID="MT.method"><other:Description><other:TranslatedText xml:lang="fr"> Local method </other:TranslatedText></other:Description><Description><TranslatedText>Ignored</TranslatedText></Description></MethodDef>
              <ItemGroupDef OID="IG.LB" Name="LB"><other:Description><TranslatedText>Wrong outer</TranslatedText></other:Description><Description><other:TranslatedText>Wrong inner</other:TranslatedText><TranslatedText> Correct group </TranslatedText></Description><ItemRef ItemOID="IT.LB.RESULT"/></ItemGroupDef>
              <ItemDef OID="IT.LB.RESULT" Name="RESULT"><other:Description><TranslatedText>Wrong outer</TranslatedText></other:Description><Description><other:TranslatedText>Wrong inner</other:TranslatedText><TranslatedText> Correct item </TranslatedText></Description><def:Origin Type="Predecessor"><other:Description><TranslatedText>Wrong outer</TranslatedText></other:Description><Description><other:TranslatedText>Wrong inner</other:TranslatedText><TranslatedText> Correct predecessor </TranslatedText></Description></def:Origin></ItemDef>
            </MetaDataVersion></Study></ODM>
            """)).Parse(false);
        Assert.Equal("Correct comment", study.GetComment("comment")!.Description);
        Assert.Equal("Local method", study.GetMethod("method")!.Description); Assert.Equal("fr", study.GetMethod("method")!.Language);
        Assert.Equal("Correct group", study.GetItemGroup("LB")!.Description);
        var item = study.GetItem("LB", "RESULT")!;
        Assert.Equal("Correct item", item.Label); Assert.Equal("Correct predecessor", item.Predecessor);
    }

    [Theory]
    [InlineData("http://www.cdisc.org/ns/odm/v1.2", "http://www.cdisc.org/ns/def/v1.0", false)]
    [InlineData("http://www.cdisc.org/ns/odm/v1.2", "http://www.cdisc.org/ns/def/v1.0", true)]
    [InlineData("http://www.cdisc.org/ns/odm/v1.3", "http://www.cdisc.org/ns/def/v2.0", false)]
    [InlineData("http://www.cdisc.org/ns/odm/v1.3", "http://www.cdisc.org/ns/def/v2.0", true)]
    [InlineData("http://www.cdisc.org/ns/odm/v1.3", "http://www.cdisc.org/ns/def/v2.1", false)]
    [InlineData("http://www.cdisc.org/ns/odm/v1.3", "http://www.cdisc.org/ns/def/v2.1", true)]
    public void BodyParserLanguagesUseFirstLocalLangAttributeAndRequireXmlNamespace(string odm, string define, bool xmlFirst)
    {
        var attributes = xmlFirst ? "xml:lang=\"en\" lang=\"local\"" : "lang=\"local\" xml:lang=\"en\"";
        var study = new XMLParser(XDocument.Parse($"""
            <ODM xmlns="{odm}" xmlns:def="{define}"><Study><MetaDataVersion>
              <CodeList OID="CL.list"><CodeListItem CodedValue="A"><Decode><TranslatedText {attributes}>Decoded</TranslatedText></Decode></CodeListItem></CodeList>
              <MethodDef OID="MT.method"><Description><TranslatedText {attributes}>Method</TranslatedText></Description></MethodDef>
            </MetaDataVersion></Study></ODM>
            """)).Parse(false);
        Assert.Equal("en", study.Language);
        Assert.Equal(xmlFirst ? "en" : null, study.GetCodeList("list")!.GetItem("A")!.Language);
        if (odm != DefineMetadata.V1.Namespaces.OdmUri) Assert.Equal(xmlFirst ? "en" : null, study.GetMethod("method")!.Language);
    }

    [Fact]
    public void BodyParserRulePropertiesOverwriteDuplicateLocalNamesButModelFieldsUseFirstAttribute()
    {
        var study = new XMLParser(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0" xmlns:val="http://www.opencdisc.org/schema/validator" xmlns:other="urn:other"><Study><MetaDataVersion>
              <val:ValidationRules><val:Range ID="FIRST" other:ID="LAST" Message=" first message " other:Message="last message" Min="1" other:Min="2" IsMetadata="Yes" other:IsMetadata="No"/></val:ValidationRules>
            </MetaDataVersion></Study></ODM>
            """)).Parse(false);
        var rule = Assert.Single(study.GetRules());
        Assert.Equal("FIRST", rule.Id); Assert.Equal(" first message ", rule.Message); Assert.True(rule.IsMetadata);
        Assert.Equal("LAST", rule.Properties["ID"]); Assert.Equal("last message", rule.Properties["Message"]);
        Assert.Equal("2", rule.Properties["Min"]); Assert.Equal("No", rule.Properties["IsMetadata"]);
        Assert.Equal(4, rule.Properties.Count);
    }

    [Theory]
    [InlineData("http://www.cdisc.org/ns/def/v1.0", "DefineV1BodyParser")]
    [InlineData("http://www.cdisc.org/ns/def/v2.0", "DefineV2BodyParser")]
    [InlineData("http://www.cdisc.org/ns/def/v2.1", "DefineV2_1BodyParser")]
    public void BodyParserFactoryRecognizesRootOwnNamespaceWithoutExplicitDeclarations(string uri, string parserType)
    {
        var document = new XDocument(new XElement(XName.Get("ODM", uri)));
        Assert.Empty(document.Root!.Attributes());
        Assert.Equal(parserType, Pinnacle21.Define.Parsers.Xml.BodyParsers.BodyParserFactory.NewBodyParser(document, false).GetType().Name);
    }

    [Fact]
    public void BodyParserFactoryUsesJavaVersionPriorityAcrossRootNamespaceAndDeclarations()
    {
        var root = new XElement(XName.Get("ODM", DefineMetadata.V2_1.Namespaces.DefUri),
            new XAttribute(XNamespace.Xmlns + "modern", DefineMetadata.V2.Namespaces.DefUri),
            new XAttribute(XNamespace.Xmlns + "legacy", DefineMetadata.V1.Namespaces.DefUri));
        var document = new XDocument(root);
        Assert.Equal("DefineV1BodyParser", Pinnacle21.Define.Parsers.Xml.BodyParsers.BodyParserFactory.NewBodyParser(document, false).GetType().Name);
        root.Attribute(XNamespace.Xmlns + "legacy")!.Remove();
        Assert.Equal("DefineV2BodyParser", Pinnacle21.Define.Parsers.Xml.BodyParsers.BodyParserFactory.NewBodyParser(document, false).GetType().Name);
        root.Attribute(XNamespace.Xmlns + "modern")!.Remove();
        Assert.Equal("DefineV2_1BodyParser", Pinnacle21.Define.Parsers.Xml.BodyParsers.BodyParserFactory.NewBodyParser(document, false).GetType().Name);
        root.Name = XName.Get("odm", DefineMetadata.V2_1.Namespaces.DefUri);
        Assert.Equal("DefineV2_1BodyParser", Pinnacle21.Define.Parsers.Xml.BodyParsers.BodyParserFactory.NewBodyParser(document, false).GetType().Name);
        root.Name = XName.Get("NotODM", DefineMetadata.V2_1.Namespaces.DefUri);
        Assert.Equal("DefineV2BodyParser", Pinnacle21.Define.Parsers.Xml.BodyParsers.BodyParserFactory.NewBodyParser(document, false).GetType().Name);
    }

    [Fact]
    public void BodyParserFactoryIgnoresDescendantDeclarationsAndMismatchedUrisAndDefaultsWithoutRoot()
    {
        var document = XDocument.Parse("""
            <ODM xmlns:def="HTTP://www.cdisc.org/ns/def/v1.0"><Study xmlns:legacy="http://www.cdisc.org/ns/def/v1.0" xmlns:modern="http://www.cdisc.org/ns/def/v2.1"/></ODM>
            """);
        Assert.Equal("DefineV2BodyParser", Pinnacle21.Define.Parsers.Xml.BodyParsers.BodyParserFactory.NewBodyParser(document, false).GetType().Name);
        Assert.Equal("DefineV2BodyParser", Pinnacle21.Define.Parsers.Xml.BodyParsers.BodyParserFactory.NewBodyParser(new XDocument(), true).GetType().Name);
        Assert.Throws<NullReferenceException>(() => Pinnacle21.Define.Parsers.Xml.BodyParsers.BodyParserFactory.NewBodyParser(null!, false));
    }

    [Fact]
    public void BodyParserDispatcherCanBeReplacedLikeJavaPublicField()
    {
        var parser = Pinnacle21.Define.Parsers.Xml.BodyParsers.BodyParserFactory.NewBodyParser(XDocument.Parse("<ODM/>"), false);
        var original = parser.Dispatcher;
        var originalListener = new RecordingGeneratorListener();
        parser.AddGeneratorListener(originalListener);
        var replacement = new EventDispatcher();
        parser.Dispatcher = replacement;
        var listener = new RecordingGeneratorListener();
        parser.AddGeneratorListener(listener);
        parser.Parse(false);
        Assert.Same(replacement, parser.Dispatcher);
        Assert.Empty(originalListener.Events);
        Assert.Equal(11, listener.Events.Count);
        original.FireTaskStart("original", 1, 2);
        Assert.Equal("original", Assert.Single(originalListener.Events).Name);
        Assert.Equal(11, listener.Events.Count);
        parser.Dispatcher = null!;
        Assert.Throws<NullReferenceException>(() => parser.AddGeneratorListener(listener));
        Assert.Throws<NullReferenceException>(() => parser.Parse());
    }

    [Theory]
    [InlineData("http://www.cdisc.org/ns/odm/v1.2", "http://www.cdisc.org/ns/def/v1.0")]
    [InlineData("http://www.cdisc.org/ns/odm/v1.3", "http://www.cdisc.org/ns/def/v2.0")]
    [InlineData("http://www.cdisc.org/ns/odm/v1.3", "http://www.cdisc.org/ns/def/v2.1")]
    public void BodyParserPropertiesKeepNullNamesReplacementOrderAndNullValues(string odm, string define)
    {
        var study = new XMLParser(XDocument.Parse($"""
            <ODM xmlns="{odm}" xmlns:def="{define}" xmlns:val="http://www.opencdisc.org/schema/validator"><Study><MetaDataVersion>
              <val:Properties><val:Property Value="first"/><val:Property Name="present" Value="named"/><val:Property Value="replacement"/><val:Property Name="empty"/></val:Properties>
            </MetaDataVersion></Study></ODM>
            """)).Parse(false);
        Assert.Equal(3, study.Properties.Count);
        Assert.Null(study.Properties.Keys.FirstOrDefault());
        Assert.Equal(new[] { "present", "empty" }, study.Properties.Keys.Skip(1));
        Assert.Equal("replacement", study.GetProperty(null));
        Assert.Equal("named", study.GetProperty("present"));
        Assert.True(study.Properties.ContainsKey("empty"));
        Assert.Null(study.GetProperty("empty"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BodyParserUsesOnlyFirstMatchingPropertiesRulesAndStandardsContainers(bool firstEmpty)
    {
        var properties = firstEmpty ? "" : "<val:Property Name=\"first\" Value=\"original\"/>";
        var rules = firstEmpty ? "" : "<val:Rule ID=\"FIRST\" Message=\"original\"/>";
        var standards = firstEmpty ? "" : "<def:Standard OID=\"STD.FIRST\" Name=\"original\"/>";
        var study = new XMLParser(XDocument.Parse($"""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.1" xmlns:val="http://www.opencdisc.org/schema/validator">
              <Study><MetaDataVersion/></Study>
              <Study><MetaDataVersion>
                <val:Properties>{properties}</val:Properties><val:ValidationRules>{rules}</val:ValidationRules><def:Standards>{standards}</def:Standards>
                <val:Properties><val:Property Name="second" Value="ignored"/></val:Properties><val:ValidationRules><val:Rule ID="SECOND"/></val:ValidationRules><def:Standards><def:Standard OID="STD.SECOND"/></def:Standards>
              </MetaDataVersion><MetaDataVersion>
                <val:Properties><val:Property Name="first" Value="overwritten"/></val:Properties><val:ValidationRules><val:Rule ID="FIRST" Message="overwritten"/></val:ValidationRules><def:Standards><def:Standard OID="STD.FIRST" Name="overwritten"/></def:Standards>
              </MetaDataVersion></Study>
            </ODM>
            """)).Parse(false);
        if (firstEmpty)
        {
            Assert.Empty(study.Properties); Assert.Empty(study.GetRules()); Assert.Empty(study.GetStandards());
        }
        else
        {
            Assert.Equal("original", Assert.Single(study.Properties).Value);
            Assert.Equal("original", Assert.Single(study.GetRules()).Message);
            Assert.Equal("original", Assert.Single(study.GetStandards()).Name);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BodyParserPublishesCodeListsOnlyAfterPropertiesProgressCallback(bool armSupport)
    {
        var parser = new InspectableBodyParser(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0" xmlns:val="http://www.opencdisc.org/schema/validator"><Study><MetaDataVersion>
              <def:leaf ID="LF.doc"/><def:CommentDef OID="COM.comment"/><MethodDef OID="MT.method"/>
              <CodeList OID="CL.list"/><CodeList OID="CL.dictionary"><ExternalCodeList Dictionary="MedDRA"/></CodeList>
              <val:Properties><val:Property Name="custom" Value="enabled"/></val:Properties>
            </MetaDataVersion></Study></ODM>
            """));
        var observations = new List<(string? Task, int CodeLists, int Dictionaries, bool Properties)>();
        var events = new List<GeneratorEvent>();
        parser.AddGeneratorListener(new CallbackGeneratorListener((_, value) =>
        {
            events.Add(value);
            if (value.Name is not ("Processing Properties..." or "Processing ItemGroupDefs...")) return;
            var current = parser.CurrentStudy;
            Assert.Single(current.GetDocuments()); Assert.Single(current.GetComments()); Assert.Single(current.GetMethods());
            observations.Add((value.Name, current.GetCodeLists().Count, current.GetDictionaries().Count, current.HasProperties));
        }));
        var study = parser.Parse(armSupport);
        Assert.Same(study, parser.CurrentStudy);
        Assert.Equal(new[] { ("Processing Properties...", 0, 0, false), ("Processing ItemGroupDefs...", 1, 1, true) }, observations.Select(value => (value.Task!, value.CodeLists, value.Dictionaries, value.Properties)));
        var maximum = armSupport ? 12 : 11;
        Assert.Equal(Enumerable.Range(1, maximum).Select(value => (long)value), events.Select(value => value.Current));
        Assert.All(events, value => { Assert.Equal(maximum, value.Maximum); Assert.Equal(GeneratorState.Processing, value.State); });
        Assert.Equal("Generating Define...", events[^1].Name);
    }

    private sealed class InspectableBodyParser(XDocument document) : Pinnacle21.Define.Parsers.Xml.BodyParsers.BodyParser(DefineMetadata.V2, document, false)
    {
        public Study CurrentStudy => Study;
    }

    [Fact]
    public void ValidationRetainsUnreferencedValueListsAndXmlInputDoesNotOwnStreams()
    {
        const string xml = """
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0"><Study><MetaDataVersion><def:ValueListDef OID="VL.LB.LBORRES"/></MetaDataVersion></Study></ODM>
            """;
        Assert.Empty(new XMLParser(XDocument.Parse(xml)).Parse().GetValueLists());
        var remaining = Assert.Single(new XMLParser(XDocument.Parse(xml), true).Parse().GetValueLists());
        Assert.Equal("LB", remaining.SourceItemGroupName);
        Assert.Equal("LBORRES", remaining.SourceItemName);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var parser = new XMLParser(stream);
        Assert.True(stream.CanRead);
        var listener = new RecordingGeneratorListener();
        parser.AddGeneratorListener(listener);
        parser.AddGeneratorListener(listener);
        parser.Parse(false);
        Assert.Equal(11, listener.Events.Count);
        Assert.Equal(Enumerable.Range(1, 11).Select(value => (long)value), listener.Events.Select(value => value.Current));
        Assert.All(listener.Events, value => Assert.Equal(11, value.Maximum));
        Assert.Throws<System.Xml.XmlException>(() => new XMLParser(new StringReader("<!DOCTYPE ODM [<!ENTITY value 'x'>]><ODM>&value;</ODM>")));
    }

    [Fact]
    public void ParsesVersion20SupplementalKeysAndSharedValueListReferences()
    {
        var study = new XMLParser(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0"><Study><MetaDataVersion StandardName="SDTM-IG" StandardVersion="3.4">
              <ItemDef OID="IT.DM.USUBJID" Name="USUBJID" DataType="text"/>
              <ItemDef OID="IT.DM.AGE" Name="AGE" DataType="integer"/>
              <ItemDef OID="IT.SUPPDM.QNAM" Name="QNAM" DataType="text"/>
              <ItemDef OID="IT.SUPPDM.QVAL" Name="QVAL" DataType="text"><def:ValueListRef ValueListOID="VL.SUPPDM.QVAL"/></ItemDef>
              <ItemDef OID="IT.LB.RESULT" Name="RESULT" DataType="text"><def:ValueListRef ValueListOID="VL.SHARED"/></ItemDef>
              <ItemDef OID="IT.LB.OTHER" Name="OTHER" DataType="text"><def:ValueListRef ValueListOID="VL.SHARED"/></ItemDef>
              <ItemDef OID="IT.LB.VALUE" Name="VALUE" DataType="text"/>
              <ItemGroupDef OID="IG.DM" Name="DM" def:Class="SPECIAL PURPOSE"><ItemRef ItemOID="IT.DM.USUBJID" KeySequence="1"/><ItemRef ItemOID="IT.DM.AGE" KeySequence="2"/></ItemGroupDef>
              <ItemGroupDef OID="IG.SUPPDM" Name="SUPPDM"><ItemRef ItemOID="IT.SUPPDM.QNAM"/><ItemRef ItemOID="IT.SUPPDM.QVAL"/></ItemGroupDef>
              <ItemGroupDef OID="IG.LB" Name="LB"><ItemRef ItemOID="IT.LB.RESULT"/><ItemRef ItemOID="IT.LB.OTHER"/></ItemGroupDef>
              <def:WhereClauseDef OID="WC.AGE"><RangeCheck Comparator="EQ" def:ItemOID="IT.SUPPDM.QNAM"><CheckValue>AGE</CheckValue></RangeCheck></def:WhereClauseDef>
              <def:ValueListDef OID="VL.SUPPDM.QVAL"><ItemRef ItemOID="IT.DM.AGE"><def:WhereClauseRef WhereClauseOID="WC.AGE"/></ItemRef></def:ValueListDef>
              <def:ValueListDef OID="VL.SHARED"><ItemRef ItemOID="IT.LB.VALUE"><def:WhereClauseRef WhereClauseOID="WC.AGE"/></ItemRef></def:ValueListDef>
            </MetaDataVersion></Study></ODM>
            """)).Parse();
        Assert.Same(DefineMetadata.V2, study.DefineMetadata);
        Assert.Null(study.GetItem("DM", "AGE"));
        Assert.Equal("USUBJID,AGE", study.GetItemGroup("DM")!.JoinedKeyVariables);
        var supplemental = Assert.Single(study.GetValueList("SUPPDM", "QVAL")!.GetItems());
        Assert.Equal(2, supplemental.KeySequence);
        Assert.Equal("USUBJID, QNAM.AGE", Pinnacle21.Define.Util.KeyVariableUtils.GetKeyVariablesText(study, study.GetItemGroup("DM")!));
        Assert.Same(supplemental, Pinnacle21.Define.Util.KeyVariableUtils.GetKeyVariables(study, study.GetItemGroup("DM")!, " qnam.age ").Single());
        Assert.Equal(3, study.GetValueLists().Count);
        Assert.NotSame(Assert.Single(study.GetValueList("LB", "RESULT")!.GetItems()), Assert.Single(study.GetValueList("LB", "OTHER")!.GetItems()));
        Assert.Equal("RESULT.SUPPDM.QNAM.EQ.AGE", study.GetValueList("LB", "RESULT")!.GetItems().Single().Name);
        Assert.Equal("OTHER.SUPPDM.QNAM.EQ.AGE", study.GetValueList("LB", "OTHER")!.GetItems().Single().Name);
    }

    [Fact]
    public void PreservesAbsentVersion21OptionalOidsAndJavaKeyOrdering()
    {
        var study = new XMLParser(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.1"><Study><MetaDataVersion><ItemGroupDef OID="IG.DM" Name="DM"/><CodeList OID="CL.SEX"/><def:Standards><def:Standard OID="STD.IG"/></def:Standards></MetaDataVersion></Study></ODM>
            """)).Parse();
        Assert.Null(study.CommentOid);
        Assert.Null(study.GetItemGroup("DM")!.CommentOid);
        Assert.Null(study.GetItemGroup("DM")!.StandardOid);
        Assert.Null(study.GetCodeList("SEX")!.CommentOid);
        Assert.Null(study.GetCodeList("SEX")!.StandardOid);
        Assert.Null(study.GetStandard("IG")!.CommentOid);
        var group = new ItemGroup { Name = "LB" };
        var first = new Item { Name = "USUBJID", KeySequence = 1, Order = "2" };
        var second = new Item { Name = "LBSEQ", KeySequence = 1, Order = "1" };
        var third = new Item { Name = "LBTESTCD", KeySequence = 2, Order = "invalid" };
        group.AddAll([first, third, second]);
        Assert.Equal(new[] { second, first, third }, Pinnacle21.Define.Util.KeyVariableUtils.GetKeyVariableItems(study, group));
        Assert.Equal(new[] { "USUBJID", "QNAM.AGE" }, Pinnacle21.Define.Util.KeyVariableUtils.ParseKeyVariables("usubjid,, QNAM.age "));
    }

    [Fact]
    public void PortsHexColumnConstantsAndGenericModelComparison()
    {
        Assert.Equal("000FFF", Pinnacle21.Define.Util.Hex.ToString([0, 15, 255]));
        Assert.Equal("A9993E364706816ABA3E25717850C26C9CD0D89D", Pinnacle21.Define.Util.Hex.Sha1("abc"));
        Assert.Equal("B59BD5AE72F314C961DA420AF32ABDA03FE4E18B", Pinnacle21.Define.Util.Hex.Sha1("é"));
        Assert.Equal("66CB1675A06C10311F991AB9D6FB62407146F653", Pinnacle21.Define.Util.Hex.Sha1("中"));
        Assert.Equal("CE38D55B76A1766B", Pinnacle21.Define.Util.Hex.Sha512("中")[..16]);
        Assert.Equal("Where Clause", Pinnacle21.Define.Excel.Sheets.ValueLevelColumns.WhereClause);
        Assert.Equal("Key Variables", Pinnacle21.Define.Excel.Sheets.DatasetColumns.KeyVariables);
        Assert.True(typeof(Study).GetProperty(nameof(Study.IsTerminologyFile))!.IsDefined(typeof(Pinnacle21.Define.Models.Annotations.TerminologyAttribute), false));
        var comparer = new Pinnacle21.Define.Util.GenericComparator<Description>();
        Assert.True(comparer.Compare(new Description { Language = "en", Text = "Same" }, new Description { Language = "en", Text = "Same" }));
        Assert.False(comparer.Compare(new Description { Text = "First" }, new Description { Text = "Second" }));
        Assert.Contains("Expected text: First", Assert.Single(comparer.Differences));
        Assert.Throws<InvalidOperationException>(() => comparer.Compare(null, new Description()));
    }

    [Theory]
    [InlineData("\u0100", "3F")]
    [InlineData("\u212A", "3F")]
    [InlineData("\U0001F600", "3F")]
    [InlineData("中\u0100\U0001F600é", "D6D03F3FA8A6")]
    public void HexHashesUseJavaGbkReplacementWithoutBestFitAndReplaceSurrogatePairsOnce(string text, string expectedBytes)
    {
        var bytes = Convert.FromHexString(expectedBytes);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes)), Pinnacle21.Define.Util.Hex.Sha1(text));
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA512.HashData(bytes)), Pinnacle21.Define.Util.Hex.Sha512(text));
    }

    [Theory]
    [InlineData(new char[] { '\uD800' }, "3F")]
    [InlineData(new char[] { '\uDC00' }, "3F")]
    [InlineData(new char[] { '\uD800', 'A', '\uDC00' }, "3F413F")]
    [InlineData(new char[] { '\uD800', '\uD800', '\uDC00', '\uDC00' }, "3F3F3F")]
    public void HexHashesReplaceMalformedUtf16WithoutLosingNeighboringCharacters(char[] characters, string expectedBytes)
    {
        var text = new string(characters);
        var bytes = Convert.FromHexString(expectedBytes);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes)), Pinnacle21.Define.Util.Hex.Sha1(text));
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA512.HashData(bytes)), Pinnacle21.Define.Util.Hex.Sha512(text));
    }

    [Fact]
    public void HexNullInputsThrowJavaNullPointerEquivalentAndEmptyInputsStillHash()
    {
        Assert.Throws<NullReferenceException>(() => Pinnacle21.Define.Util.Hex.ToString(null!));
        Assert.Throws<NullReferenceException>(() => Pinnacle21.Define.Util.Hex.Sha1(null!));
        Assert.Throws<NullReferenceException>(() => Pinnacle21.Define.Util.Hex.Sha512(null!));
        Assert.Equal("", Pinnacle21.Define.Util.Hex.ToString([]));
        Assert.Equal("DA39A3EE5E6B4B0D3255BFEF95601890AFD80709", Pinnacle21.Define.Util.Hex.Sha1(""));
        Assert.Equal("CF83E1357EEFB8BDF1542850D66D8007D620E4050B5715DC83F4A921D36CE9CE47D0D13C5D85F2B0FF8318D2877EEC2F63B931BD47417A81A538327AF927DA3E", Pinnacle21.Define.Util.Hex.Sha512(""));
    }

    private sealed class RecordingGeneratorListener : IGeneratorListener
    {
        public List<GeneratorEvent> Events { get; } = [];
        public void GeneratorProgressUpdated(GeneratorEvent value) => Events.Add(value);
        public void GeneratorStarted(GeneratorEvent value) { }
        public void GeneratorStopped(GeneratorEvent value) { }
    }

    [Fact]
    public void GeneratorEventConstructorsKeepJavaNullStatesAndSentinelValues()
    {
        var before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var empty = new GeneratorEvent();
        Assert.InRange(empty.Timestamp, before, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Assert.Null(empty.State); Assert.Equal(-1, empty.Current); Assert.Equal(-1, empty.Maximum); Assert.Null(empty.Name); Assert.Null(empty.Subevent);
        var progress = new GeneratorEvent(GeneratorState.Processing, 4, 12, " Task ");
        Assert.Equal(GeneratorState.Processing, progress.State); Assert.Equal(4, progress.Current); Assert.Equal(12, progress.Maximum); Assert.Equal(" Task ", progress.Name);
        var named = new GeneratorEvent(GeneratorState.Generating, "output.xml");
        Assert.Equal(-1, named.Current); Assert.Equal(-1, named.Maximum); Assert.Equal("output.xml", named.Name);
        var current = new GeneratorEvent(GeneratorState.Parsing, 7);
        Assert.Equal(7, current.Current); Assert.Equal(-1, current.Maximum); Assert.Null(current.Name);
        var step = new GeneratorEvent(GeneratorState.Completed, 8, "complete");
        Assert.Equal(8, step.Current); Assert.Equal(-1, step.Maximum); Assert.Equal("complete", step.Name);
        Assert.Null(new GeneratorEvent(null, "name").State);
        Assert.Null(new GeneratorEvent(null, 1).State);
        Assert.Null(new GeneratorEvent(null, 1, "name").State);
        progress.Subevent = step; Assert.Same(step, progress.Subevent);
        progress.Subevent = null; Assert.Null(progress.Subevent);
    }

    [Fact]
    public void EventDispatcherUsesOrderedSnapshotsSharedEventsAndCallbackSpecificStates()
    {
        var dispatcher = new EventDispatcher();
        var calls = new List<(string Listener, string Callback, GeneratorEvent Event)>();
        var added = new CallbackGeneratorListener((callback, value) => calls.Add(("added", callback, value)));
        var second = new CallbackGeneratorListener((callback, value) => calls.Add(("second", callback, value)));
        var changed = false;
        var first = new CallbackGeneratorListener((callback, value) =>
        {
            calls.Add(("first", callback, value));
            if (changed) return;
            changed = true;
            Assert.True(dispatcher.Remove(second));
            dispatcher.Add(added);
            value.Subevent = new GeneratorEvent(GeneratorState.Parsing, "nested");
        });
        dispatcher.Add(first); dispatcher.Add(second); dispatcher.Add(first);
        dispatcher.FireTaskStart("start", 1, 3);
        Assert.Equal(new[] { "first", "second" }, calls.Select(call => call.Listener));
        Assert.All(calls, call => Assert.Equal("updated", call.Callback));
        Assert.Same(calls[0].Event, calls[1].Event);
        Assert.Equal("nested", calls[1].Event.Subevent!.Name);
        Assert.Equal(GeneratorState.Processing, calls[0].Event.State); Assert.Equal("start", calls[0].Event.Name);
        Assert.Equal(1, calls[0].Event.Current); Assert.Equal(3, calls[0].Event.Maximum);
        calls.Clear();
        dispatcher.FireTaskIncrement("increment", 2, 3);
        Assert.Equal(new[] { "first", "added" }, calls.Select(call => call.Listener));
        Assert.Equal(GeneratorState.Processing, calls[0].Event.State); Assert.Equal(2, calls[0].Event.Current);
        calls.Clear(); dispatcher.FireTaskCompleted("done", 3, 3);
        Assert.Equal(GeneratorState.Completed, calls[0].Event.State); Assert.Equal("done", calls[0].Event.Name);
        calls.Clear(); dispatcher.FireGenerating("output.xml");
        Assert.Equal(GeneratorState.Generating, calls[0].Event.State); Assert.Equal(-1, calls[0].Event.Current); Assert.Equal(-1, calls[0].Event.Maximum);
        Assert.Equal("output.xml", calls[0].Event.Name);
        calls.Clear(); dispatcher.FireStarted();
        Assert.All(calls, call => { Assert.Equal("started", call.Callback); Assert.Null(call.Event.State); Assert.Null(call.Event.Name); Assert.Equal(-1, call.Event.Current); Assert.Equal(-1, call.Event.Maximum); });
        calls.Clear(); dispatcher.FireStopped();
        Assert.All(calls, call => { Assert.Equal("stopped", call.Callback); Assert.Null(call.Event.State); });
        dispatcher.Clear(); calls.Clear(); dispatcher.FireTaskStart("empty", 0, 0); Assert.Empty(calls);
        Assert.False(dispatcher.Remove(first));
    }

    private sealed class CallbackGeneratorListener(Action<string, GeneratorEvent> callback) : IGeneratorListener
    {
        public void GeneratorProgressUpdated(GeneratorEvent value) => callback("updated", value);
        public void GeneratorStarted(GeneratorEvent value) => callback("started", value);
        public void GeneratorStopped(GeneratorEvent value) => callback("stopped", value);
    }

    private sealed class ShortReadStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 17));
    }

    [Theory]
    [InlineData("DM", "DM", "SUPPDM", false)]
    [InlineData("LBCO", "LB", "SUPPLBCO", true)]
    [InlineData("SUPPLBCO", "LB", "SUPPLBCO", true)]
    [InlineData("APDMCO", "APDM", "SQAPDMCO", true)]
    [InlineData("SQAPDMCO", "APDM", "SQAPDMCO", true)]
    [InlineData("POOLDEFAB", "POOLDEF", "SUPPPOOLDEFAB", true)]
    [InlineData("RELSUB", "RELSUB", "SUPPRELSUB", false)]
    public void ResolvesDatasetDomainsSupplementNamesAndSplitStatus(string name, string domain, string supplement, bool split)
    {
        var group = new ItemGroup { Name = name };
        Assert.Equal(domain, group.Domain);
        Assert.Equal(supplement, group.SuppName);
        Assert.Equal(split, group.IsSplit("SDTM"));
        Assert.False(new ItemGroup { Name = "ADLB" }.IsSplit("ADaM"));
    }

    [Fact]
    public void UnnamedDatasetsUseJavaNullConcatenationAndRejectNullLookups()
    {
        var unnamed = new ItemGroup();
        Assert.Equal("SUPPnull", unnamed.SuppName);
        Assert.Throws<NullReferenceException>(() => unnamed.Domain);
        Assert.Throws<NullReferenceException>(() => unnamed.IsSplit("SDTM"));
        Assert.Null(new Study().GetItemGroupByOid(null));
        Assert.Null(new Study().GetValueList((string?)null));
        var study = new Study();
        study.SetItemGroup(unnamed);
        study.SetValueList("LB", "LBORRES", new ValueList("LB", "LBORRES"));
        Assert.Throws<NullReferenceException>(() => study.GetItemGroupByOid(null));
        Assert.Throws<NullReferenceException>(() => study.GetValueList((string?)null));

        var matched = ParseUnnamedSupplement("SUPPnull");
        Assert.Empty(matched.GetItemGroup(null)!.GetItems());
        Assert.Equal("A", Assert.Single(ParseUnnamedSupplement("SUPP").GetItemGroup(null)!.GetItems()).Name);
    }

    [Fact]
    public void MissingOriginTypeMatchesJavaNullEquals()
    {
        var document = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0"><Study><MetaDataVersion>
              <ItemGroupDef OID="IG.DM" Name="DM"><ItemRef ItemOID="IT.DM.A" Mandatory="Yes"/></ItemGroupDef>
              <ItemDef OID="IT.DM.A" Name="A"><def:Origin/></ItemDef>
            </MetaDataVersion></Study></ODM>
            """);
        Assert.Throws<NullReferenceException>(() => new XMLParser(document).Parse());
        document.Descendants().Single(element => element.Name.LocalName == "Origin").SetAttributeValue("Type", "Predecessor");
        Assert.Equal("Predecessor", new XMLParser(document).Parse().GetItem("DM", "A")!.Origin);
    }

    [Fact]
    public void PropertiesRequireValPrefixOnOdmAndKeepExistingValueLevelKeys()
    {
        const string validator = "http://www.opencdisc.org/schema/validator";
        var declaredOnChild = XDocument.Parse($"""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0">
              <Study><MetaDataVersion xmlns:val="{validator}"><val:Properties><val:Property Name="custom" Value="enabled"/></val:Properties></MetaDataVersion></Study>
            </ODM>
            """);
        Assert.False(new XMLParser(declaredOnChild).Parse().HasProperties);
        var otherPrefix = XDocument.Parse($"""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0" xmlns:v="{validator}">
              <Study><MetaDataVersion><v:Properties><v:Property Name="custom" Value="enabled"/></v:Properties></MetaDataVersion></Study>
            </ODM>
            """);
        Assert.False(new XMLParser(otherPrefix).Parse().HasProperties);
        Assert.Throws<NullReferenceException>(() => new XMLParser(XDocument.Parse("<Study/>")).Parse());

        var study = new XMLParser(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0"><Study><MetaDataVersion>
              <ItemDef OID="IT.DM.AGE" Name="AGE" DataType="integer"/>
              <ItemDef OID="IT.SUPPDM.QNAM" Name="QNAM" DataType="text"/>
              <ItemDef OID="IT.SUPPDM.QVAL" Name="QVAL" DataType="text"><def:ValueListRef ValueListOID="VL.SUPPDM.QVAL"/></ItemDef>
              <ItemGroupDef OID="IG.DM" Name="DM"><ItemRef ItemOID="IT.DM.AGE" KeySequence="2" Mandatory="Yes"/></ItemGroupDef>
              <ItemGroupDef OID="IG.SUPPDM" Name="SUPPDM"><ItemRef ItemOID="IT.SUPPDM.QNAM"/><ItemRef ItemOID="IT.SUPPDM.QVAL"/></ItemGroupDef>
              <def:WhereClauseDef OID="WC.AGE"><RangeCheck Comparator="EQ" def:ItemOID="IT.SUPPDM.QNAM"><CheckValue>AGE</CheckValue></RangeCheck></def:WhereClauseDef>
              <def:ValueListDef OID="VL.SUPPDM.QVAL"><ItemRef ItemOID="IT.DM.AGE" KeySequence="9" Mandatory="Yes"><def:WhereClauseRef WhereClauseOID="WC.AGE"/></ItemRef></def:ValueListDef>
            </MetaDataVersion></Study></ODM>
            """)).Parse();
        Assert.Null(study.GetItem("DM", "AGE"));
        Assert.Equal("AGE", study.GetItemGroup("DM")!.JoinedKeyVariables);
        Assert.Equal(9, Assert.Single(study.GetValueList("SUPPDM", "QVAL")!.GetItems()).KeySequence);

        var withoutParentKey = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0"><Study><MetaDataVersion>
              <ItemDef OID="IT.DM.AGE" Name="AGE" DataType="integer"/>
              <ItemDef OID="IT.SUPPDM.QNAM" Name="QNAM" DataType="text"/>
              <ItemDef OID="IT.SUPPDM.QVAL" Name="QVAL" DataType="text"><def:ValueListRef ValueListOID="VL.SUPPDM.QVAL"/></ItemDef>
              <ItemGroupDef OID="IG.DM" Name="DM"><ItemRef ItemOID="IT.DM.AGE" Mandatory="Yes"/></ItemGroupDef>
              <ItemGroupDef OID="IG.SUPPDM" Name="SUPPDM"><ItemRef ItemOID="IT.SUPPDM.QNAM"/><ItemRef ItemOID="IT.SUPPDM.QVAL"/></ItemGroupDef>
              <def:WhereClauseDef OID="WC.AGE"><RangeCheck Comparator="EQ" def:ItemOID="IT.SUPPDM.QNAM"><CheckValue>AGE</CheckValue></RangeCheck></def:WhereClauseDef>
              <def:ValueListDef OID="VL.SUPPDM.QVAL"><ItemRef ItemOID="IT.DM.AGE" KeySequence="9" Mandatory="Yes"><def:WhereClauseRef WhereClauseOID="WC.AGE"/></ItemRef></def:ValueListDef>
            </MetaDataVersion></Study></ODM>
            """);
        var retained = new XMLParser(withoutParentKey).Parse();
        Assert.Equal("", retained.GetItemGroup("DM")!.JoinedKeyVariables);
        Assert.Equal(9, Assert.Single(retained.GetValueList("SUPPDM", "QVAL")!.GetItems()).KeySequence);

        var missing = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0"><Study><MetaDataVersion>
              <ItemDef OID="IT.SUPPDM.QNAM" Name="QNAM" DataType="text"/>
              <ItemGroupDef OID="IG.DM" Name="DM"><ItemRef ItemOID="IT.MISSING" KeySequence="2"/></ItemGroupDef>
              <ItemGroupDef OID="IG.SUPPDM" Name="SUPPDM"><ItemRef ItemOID="IT.SUPPDM.QNAM"/></ItemGroupDef>
              <def:ValueListDef OID="VL.X"><ItemRef ItemOID="IT.MISSING"/></def:ValueListDef>
            </MetaDataVersion></Study></ODM>
            """);
        Assert.Throws<NullReferenceException>(() => new XMLParser(missing).Parse());
        missing.Descendants().Single(element => element.Name.LocalName == "ItemRef" && (string?)element.Attribute("ItemOID") == "IT.MISSING" && element.Parent!.Name.LocalName == "ItemGroupDef").SetAttributeValue("KeySequence", "");
        var parsed = new XMLParser(missing).Parse();
        Assert.Equal(2, parsed.GetItemGroups().Count);
        Assert.Empty(parsed.GetValueLists());
    }

    [Fact]
    public void NestedMarkupUsesJavaDirectTextAndBlankPageRefsFallThrough()
    {
        var study = new XMLParser(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0" xmlns:arm="http://www.cdisc.org/ns/arm/v1.0">
              <Study><GlobalVariables><StudyName>S <b>x</b></StudyName></GlobalVariables><MetaDataVersion>
                <def:leaf ID="LF.acrf"><def:title>CRF <b>bold</b></def:title></def:leaf>
                <MethodDef OID="MT.x" Name="X" Type="Computation"><Description><TranslatedText>D <b>E</b> F</TranslatedText></Description><FormalExpression Context="SAS">x <y>1</y>;</FormalExpression></MethodDef>
                <ItemDef OID="IT.DM.A" Name="A" DataType="text"><Description><TranslatedText>A <b>B</b> C</TranslatedText></Description><def:Origin Type="Predecessor"><Description><TranslatedText>LB <b>X</b></TranslatedText></Description></def:Origin></ItemDef>
                <ItemGroupDef OID="IG.DM" Name="DM"><ItemRef ItemOID="IT.DM.A" MethodOID="MT.x" Mandatory="Yes"/></ItemGroupDef>
                <def:WhereClauseDef OID="WC.x"><RangeCheck Comparator="EQ" def:ItemOID="IT.DM.A"><CheckValue>V <z>W</z> X</CheckValue></RangeCheck></def:WhereClauseDef>
                <arm:AnalysisResultDisplays><arm:ResultDisplay OID="RD.t" Name="Table 1">
                  <Description><TranslatedText xml:lang="en">Display <b>bold</b> tail</TranslatedText></Description>
                  <def:DocumentRef leafID="LF.acrf"><def:PDFPageRef PageRefs="  " FirstPage="4" LastPage="6"/></def:DocumentRef>
                  <arm:AnalysisResult OID="AR.a" ParameterOID="IT.DM.A">
                    <arm:AnalysisDatasets><arm:AnalysisDataset ItemGroupOID="IG.DM"><def:WhereClauseRef WhereClauseOID="WC.missing"/></arm:AnalysisDataset></arm:AnalysisDatasets>
                    <arm:ProgrammingCode Context="SAS"><arm:Code>proc <x>means</x>;</arm:Code></arm:ProgrammingCode>
                  </arm:AnalysisResult>
                </arm:ResultDisplay></arm:AnalysisResultDisplays>
              </MetaDataVersion></Study>
            </ODM>
            """)).Parse();
        Assert.Equal("S", study.Name);
        Assert.Equal("CRF", study.GetDocument("acrf")!.Title);
        Assert.Equal("D  F", study.GetMethod("x")!.Description);
        Assert.Equal("x ;", study.GetMethod("x")!.ExpressionCode);
        var item = study.GetItem("DM", "A")!;
        Assert.Equal("A  C", item.Label);
        Assert.Equal("LB", item.Predecessor);
        Assert.Equal("V  X", Assert.Single(study.GetWhereClause("DM.A.EQ.V  X")!.GetRangeChecks()).GetValues().Single());
        Assert.Contains(study.GetWhereClauses(), where => where is null);
        var display = Assert.Single(study.GetResultDisplays());
        Assert.Equal("en", display.Description!.Language);
        Assert.Equal("Display  tail", display.Description.Text);
        Assert.Equal("4-6", display.DocumentReference!.Pages);
        var result = Assert.Single(display.GetAnalysisResults());
        Assert.Equal("proc ;", result.ProgrammingCode!.Code);
        Assert.Null(Assert.Single(result.AnalysisDatasets!.GetDatasets()).WhereClause);
    }

    private static Study ParseUnnamedSupplement(string supplementName)
    {
        var document = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0"><Study><MetaDataVersion>
              <ItemGroupDef OID="IG.UNNAMED"><ItemRef ItemOID="IT.A" KeySequence="1"/></ItemGroupDef>
              <ItemDef OID="IT.A" Name="A"/>
              <def:ValueListDef OID="VL.A"><ItemRef ItemOID="IT.A"/></def:ValueListDef>
            </MetaDataVersion></Study></ODM>
            """);
        document.Descendants().Single(element => element.Name.LocalName == "ItemGroupDef").AddAfterSelf(
            new XElement(document.Root!.Name.Namespace + "ItemGroupDef", new XAttribute("OID", "IG.SUPP"), new XAttribute("Name", supplementName)));
        return new XMLParser(document).Parse();
    }

    [Fact]
    public void ValueListsIndexByWhereClauseAndOidWhileEqualityUsesItemIdentity()
    {
        var first = new Item { Oid = "LB.ALT", Name = "ALT", WhereClauseOid = "ALT" };
        var other = new Item { Oid = "LB.AST", Name = "AST", WhereClauseOid = "AST" };
        var list = new ValueList("LB", "LBORRES").Add(first).Add(other);
        var equal = new ValueList("LB", "LBORRES").Add(other).Add(first);
        Assert.Equal(list, equal);
        Assert.Equal(list.GetHashCode(), equal.GetHashCode());
        Assert.Same(first, list.GetItem("ALT"));
        Assert.Same(other, list.GetItemByOid("LB.AST"));
        Assert.True(list.HasItemWithOid("LB.ALT"));
        Assert.NotEqual(list, new ValueList("LB", "LBORRES").Add(new Item { Oid = "LB.ALT", WhereClauseOid = "ALT" }).Add(other));
        var study = new Study();
        study.SetValueList("LB", "LBORRES", list);
        Assert.Same(list, study.GetValueList("LB.LBORRES"));
        Assert.Same(first, study.GetItemByOid("LB.ALT"));
    }

    [Fact]
    public void ValueListsIndexNullItemOidsAndPreserveConstructorText()
    {
        var list = new ValueList(" LB ", " RESULT ");
        Assert.Equal(" LB . RESULT ", list.Oid);
        var first = new Item { WhereClauseOid = "FIRST" }; var replacement = new Item { WhereClauseOid = "SECOND" };
        list.Add(first).Add(replacement);
        Assert.True(list.HasItemWithOid(null)); Assert.Same(replacement, list.GetItemByOid(null));
        Assert.Equal(new[] { first, replacement }, list.GetItems());
        Assert.Equal("ValueList{oid=' LB . RESULT ', sourceItemGroupName=' LB ', sourceItemName=' RESULT '}", list.ToString());
        var unnamed = new ValueList(null!, null!);
        Assert.Equal("null.null", unnamed.Oid); Assert.Null(unnamed.SourceItemGroupName); Assert.Null(unnamed.SourceItemName);
    }

    [Fact]
    public void KeepsKeysOrderedAndReturnsCollectionSnapshotsWithSharedItems()
    {
        var group = new ItemGroup { Name = "DM", Oid = "DM" }.SetKeys("USUBJID, QNAM.AGE, USUBJID");
        var subject = new Item { Name = "USUBJID", Oid = "DM.USUBJID", Order = "2" };
        var age = new Item { Name = "AGE", Oid = "DM.AGE", Order = "1" };
        group.AddAll([subject, age]);
        Assert.Equal(1, subject.KeySequence);
        Assert.Equal(new[] { "USUBJID", "QNAM.AGE" }, group.KeyVariables);
        group.SetKeys(" ");
        Assert.Equal("USUBJID,QNAM.AGE", group.JoinedKeyVariables);
        group.SortItemsByOrder();
        Assert.Same(age, group.GetItemAt(0));
        Assert.Null(group.GetItemAt(5));
        var snapshot = group.GetItems();
        snapshot.Clear();
        Assert.Equal(2, group.GetItems().Count);
        var study = new Study { Name = "  Test Study ", StandardName = "SDTM-IG", StandardVersion = "3.4" };
        study.SetItemGroup(group);
        Assert.Equal("Test-Study.SDTM-IG.3.4", study.Oid);
        Assert.Equal(1, study.GetKeyVariablePosition("DM", "USUBJID"));
        Assert.Null(study.GetKeyVariablePosition("DM", "NOTFOUND"));
        Assert.Same(subject, study.GetItemByOid("DM.USUBJID"));
        var itemSnapshot = study.GetItems();
        subject.Label = "Updated";
        Assert.Equal("Updated", itemSnapshot.Single(item => item.Name == "USUBJID").Label);
    }

    [Theory]
    [InlineData("SetName", nameof(Study.Name), true)]
    [InlineData("SetDescription", nameof(Study.Description), true)]
    [InlineData("SetProtocol", nameof(Study.Protocol), true)]
    [InlineData("SetStandardName", nameof(Study.StandardName), true)]
    [InlineData("SetStandardVersion", nameof(Study.StandardVersion), true)]
    [InlineData("SetBaseStandardName", nameof(Study.BaseStandardName), true)]
    [InlineData("SetBaseStandardVersion", nameof(Study.BaseStandardVersion), true)]
    [InlineData("SetDefineVersion", nameof(Study.DefineVersion), false)]
    [InlineData("SetPublisher", nameof(Study.Publisher), true)]
    [InlineData("SetLanguage", nameof(Study.Language), true)]
    [InlineData("SetCommentOid", nameof(Study.CommentOid), false)]
    [InlineData("SetSdtmCtVersion", nameof(Study.SdtmCtVersion), true)]
    [InlineData("SetAdamCtVersion", nameof(Study.AdamCtVersion), true)]
    [InlineData("SetSendCtVersion", nameof(Study.SendCtVersion), true)]
    public void StudyStringSettersExposeFluentJavaApisAndPreserveTrimSemantics(string method, string property, bool trim)
    {
        var setter = typeof(Study).GetMethod(method, [typeof(string)]);
        Assert.NotNull(setter); Assert.Equal(typeof(Study), setter.ReturnType);
        var getter = typeof(Study).GetProperty(property)!;
        var study = new Study();
        const string text = "\u001f Value \u001f";
        Assert.Same(study, setter.Invoke(study, [text]));
        Assert.Equal(trim ? "Value" : text, getter.GetValue(study));
        Assert.Same(study, setter.Invoke(study, ["\u2003Value\u2003"]));
        Assert.Equal("\u2003Value\u2003", getter.GetValue(study));
        Assert.Same(study, setter.Invoke(study, [null])); Assert.Null(getter.GetValue(study));
    }

    [Fact]
    public void StudyTerminologySetterIsFluentAndAcceptsBothBooleanValues()
    {
        var setter = typeof(Study).GetMethod("SetTerminologyFile", [typeof(bool)]);
        Assert.NotNull(setter); Assert.Equal(typeof(Study), setter.ReturnType);
        var study = new Study();
        Assert.False(study.IsTerminologyFile);
        Assert.Same(study, setter.Invoke(study, [true])); Assert.True(study.IsTerminologyFile);
        Assert.Same(study, setter.Invoke(study, [false])); Assert.False(study.IsTerminologyFile);
        Assert.Same(study, study.SetName(" Study Name ").SetStandardName(" ADaM-IG ").SetStandardVersion(" 1.3 ").SetTerminologyFile(true));
        Assert.Equal("Study-Name.ADaM-IG.1.3", study.Oid); Assert.True(study.IsAdam); Assert.True(study.IsTerminologyFile);
    }

    [Theory]
    [InlineData("\u2003 \u2003", "SDTM-IG.3.4")]
    [InlineData("\u2003  \u2003", "SDTM-IG.3.4")]
    [InlineData("\u00A0 \u00A0", "\u00A0-\u00A0.SDTM-IG.3.4")]
    [InlineData(" Study Name ", "Study-Name.SDTM-IG.3.4")]
    [InlineData(null, "SDTM-IG.3.4")]
    public void StudyOidsDefaultJavaBlankNamesBeforeReplacingSpaces(string? name, string expected)
    {
        var study = new Study { Name = name, StandardName = "SDTM-IG", StandardVersion = "3.4" };
        Assert.Equal(expected, study.Oid);
    }

    [Fact]
    public void DatasetKeySnapshotsAreMutableOrderedSetsIndependentOfTheModel()
    {
        var group = new ItemGroup().SetKeys("USUBJID,QNAM.AGE,SEQ");
        var snapshot = Assert.IsAssignableFrom<ISet<string>>(group.KeyVariables);
        Assert.Equal(new[] { "USUBJID", "QNAM.AGE", "SEQ" }, snapshot);
        Assert.False(snapshot.Add("USUBJID"));
        Assert.True(snapshot.Remove("QNAM.AGE")); Assert.True(snapshot.Add("QNAM.AGE"));
        Assert.Equal(new[] { "USUBJID", "SEQ", "QNAM.AGE" }, snapshot);
        snapshot.UnionWith(["NEW", "NEW"]);
        Assert.Equal(new[] { "USUBJID", "SEQ", "QNAM.AGE", "NEW" }, snapshot);
        Assert.True(snapshot.Add(null!)); Assert.False(snapshot.Add(null!)); Assert.True(snapshot.Remove(null!));
        Assert.Equal("USUBJID,QNAM.AGE,SEQ", group.JoinedKeyVariables);
        var study = new Study(); study.SetItemGroup(group);
        Assert.Equal(2, study.GetKeyVariablePosition(null, "QNAM.AGE"));
        snapshot.Clear(); Assert.Empty(snapshot);
        Assert.Equal(new[] { "USUBJID", "QNAM.AGE", "SEQ" }, group.KeyVariables);
        var oldSnapshot = group.KeyVariables;
        group.SetKeys("OTHER");
        Assert.Equal(new[] { "USUBJID", "QNAM.AGE", "SEQ" }, oldSnapshot);
        Assert.Equal("OTHER", group.JoinedKeyVariables);
    }

    [Fact]
    public void DatasetSubcategoryTextUsesJavaNullJoinWithoutChangingTheLiveList()
    {
        var group = new ItemGroup();
        Assert.Equal("", group.JoinedSubcategories);
        group.Subcategories.AddRange(["First", null!, "", " Last "]);
        Assert.Equal("First, null, ,  Last ", group.JoinedSubcategories);
        Assert.Null(group.Subcategories[1]);
        group.Subcategories.RemoveAt(0);
        Assert.Equal("null, ,  Last ", group.JoinedSubcategories);
    }

    [Theory]
    [InlineData("RELSUB", false)]
    [InlineData("APRELSUB", false)]
    [InlineData("SUPPDM", false)]
    [InlineData("SUPPDMCO", true)]
    [InlineData("SQAPDM", false)]
    [InlineData("SQAPDMCO", true)]
    [InlineData("APDM", false)]
    [InlineData("APDMCO", true)]
    public void DatasetSplitChecksBypassNullStandardsInJavaEarlyReturnBranches(string name, bool expected)
    {
        Assert.Equal(expected, new ItemGroup { Name = name }.IsSplit(null!));
        Assert.Throws<NullReferenceException>(() => new ItemGroup { Name = "DM" }.IsSplit(null!));
        Assert.Throws<NullReferenceException>(() => new ItemGroup { Name = "ADLB" }.IsSplit(null!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    [InlineData("\u2003")]
    public void BlankKeyVariableParsingReturnsJavaReadOnlyEmptyLists(string? text)
    {
        var keys = Assert.IsAssignableFrom<IList<string>>(Pinnacle21.Define.Util.KeyVariableUtils.ParseKeyVariables(text));
        Assert.Empty(keys); Assert.True(keys.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => keys.Add("CHANGED"));
        Assert.Empty(Pinnacle21.Define.Util.KeyVariableUtils.ParseKeyVariables(text));
    }

    [Theory]
    [InlineData(",,,", 0)]
    [InlineData(" , \t, ", 0)]
    [InlineData(" usubjid, usubjid, , age ", 3)]
    public void NonblankKeyVariableParsingReturnsIndependentMutableListsEvenWhenNoTokensRemain(string text, int count)
    {
        var keys = Assert.IsAssignableFrom<IList<string>>(Pinnacle21.Define.Util.KeyVariableUtils.ParseKeyVariables(text));
        Assert.Equal(count, keys.Count); Assert.False(keys.IsReadOnly);
        if (count == 3) Assert.Equal(new[] { "USUBJID", "USUBJID", "AGE" }, keys);
        keys.Add("CHANGED"); Assert.Equal(count + 1, keys.Count);
        Assert.Equal(count, Pinnacle21.Define.Util.KeyVariableUtils.ParseKeyVariables(text).Count);
        keys.Clear(); Assert.Empty(keys);
        Assert.Empty(Pinnacle21.Define.Util.KeyVariableUtils.GetKeyVariables(null!, null!, ",,,"));
    }

    [Fact]
    public void KeyVariableParsingUsesDefaultCultureAndTextPreservesNullNames()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
            Assert.Equal(new[] { "STUDYİD", "QNAM.VİSİT" }, Pinnacle21.Define.Util.KeyVariableUtils.ParseKeyVariables("studyid, qnam.visit"));
            var named = new Item { Name = "STUDYİD" };
            var group = new ItemGroup(); group.Add(named);
            Assert.Same(named, Assert.Single(Pinnacle21.Define.Util.KeyVariableUtils.GetKeyVariables(new Study(), group, "studyid")));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
        var unnamed = new Item { KeySequence = 1 };
        var keys = new ItemGroup(); keys.AddAll([unnamed, new Item { Name = "SEQ", KeySequence = 2 }]);
        Assert.Equal("null, SEQ", Pinnacle21.Define.Util.KeyVariableUtils.GetKeyVariablesText(new Study(), keys));
        var onlyUnnamed = new ItemGroup(); onlyUnnamed.Add(unnamed);
        Assert.Equal("null", Pinnacle21.Define.Util.KeyVariableUtils.GetKeyVariablesText(new Study(), onlyUnnamed));
        Assert.Null(Pinnacle21.Define.Util.KeyVariableUtils.GetKeyVariablesText(new Study(), new ItemGroup()));
        var supplementalStudy = new Study();
        var parent = new ItemGroup { Name = "DM" };
        var supplement = new ItemGroup { Name = "SUPPDM" };
        supplement.Add(new Item { Name = "QVAL", ValueListOid = "SUPPDM.QVAL" });
        supplement.Add(new Item { Oid = "null.QNAM", Name = "QNAM" });
        supplementalStudy.SetItemGroup(parent);
        supplementalStudy.SetItemGroup(supplement);
        var valueItem = new Item { Oid = "IT.AGE", WhereClauseOid = "WC.AGE" };
        supplementalStudy.SetValueList("SUPPDM", "QVAL", new ValueList("SUPPDM", "QVAL").Add(valueItem));
        supplementalStudy.SetWhereClause("WC.AGE", new WhereClause().Add(new RangeCheck { ItemOid = "QNAM", Comparator = "EQ" }.AddValue("AGE")));
        Assert.Same(valueItem, Assert.Single(Pinnacle21.Define.Util.KeyVariableUtils.GetKeyVariables(supplementalStudy, parent, "QNAM.AGE")));
    }

    [Fact]
    public void KeyParsingKeepsJavaTrimAndDatasetKeysUseStrip()
    {
        Assert.Equal(new[] { "USUBJID\u2003", "\u00A0AGE" }, Pinnacle21.Define.Util.KeyVariableUtils.ParseKeyVariables("usubjid\u2003,\u00A0age"));
        Assert.Equal(new[] { "USUBJID" }, Pinnacle21.Define.Util.KeyVariableUtils.ParseKeyVariables(" usubjid "));
        Assert.Equal("USUBJID", new ItemGroup().SetKeys("USUBJID\u2003").JoinedKeyVariables);
        Assert.Equal("USUBJID\u00A0", new ItemGroup().SetKeys("USUBJID\u00A0").JoinedKeyVariables);
        Assert.Equal("QNAM.\u2003AGE", new ItemGroup().SetKeys("QNAM.\u2003AGE").JoinedKeyVariables);
    }

    [Fact]
    public void RangeCheckValueSnapshotsAreMutableOrderedSetsIndependentOfTheModel()
    {
        var check = new RangeCheck().AddValues(["A", "B", "A", null, "\t"]);
        var snapshot = Assert.IsAssignableFrom<ISet<string>>(check.GetValues());
        Assert.Equal(new[] { "A", "B", "" }, snapshot);
        Assert.False(snapshot.Add("A"));
        Assert.True(snapshot.Remove("A")); Assert.True(snapshot.Add("A"));
        Assert.Equal(new[] { "B", "", "A" }, snapshot);
        snapshot.UnionWith(["C", "C", "D"]);
        snapshot.IntersectWith(["D", "A", "B"]);
        Assert.Equal(new[] { "B", "A", "D" }, snapshot);
        snapshot.SymmetricExceptWith(["A", "E", "E"]);
        Assert.Equal(new[] { "B", "D", "E" }, snapshot);
        snapshot.ExceptWith(["D"]);
        Assert.True(snapshot.SetEquals(["E", "B"]));
        Assert.True(snapshot.IsSubsetOf(["E", "B", "F"]));
        Assert.True(snapshot.IsProperSubsetOf(["E", "B", "F"]));
        Assert.True(snapshot.IsSupersetOf(["B"]));
        Assert.True(snapshot.IsProperSupersetOf(["B"]));
        Assert.True(snapshot.Overlaps(["E"]));
        snapshot.IntersectWith(snapshot); Assert.Equal(new[] { "B", "E" }, snapshot);
        var copy = new string[2]; snapshot.CopyTo(copy, 0); Assert.Equal(new[] { "B", "E" }, copy);
        snapshot.SymmetricExceptWith(snapshot); Assert.Empty(snapshot);
        Assert.Equal(new[] { "A", "B", "" }, check.GetValues());
        var another = Assert.IsAssignableFrom<ISet<string>>(check.GetValues()); another.ExceptWith(another); Assert.Empty(another);
        Assert.Equal(3, check.GetValues().Count);
        Assert.True(another.Add(null!)); Assert.False(another.Add(null!)); Assert.True(another.Contains(null!));
        Assert.Null(Assert.Single(another)); Assert.True(another.SetEquals(new string[] { null! }));
        var nullCopy = new string[1]; another.CopyTo(nullCopy, 0); Assert.Null(nullCopy[0]);
        Assert.True(another.Remove(null!)); Assert.Empty(another);
    }

    [Fact]
    public void DatasetBooleanSettersUseJavaYesOrNullValuesAndRemainFluent()
    {
        var group = new ItemGroup();
        Assert.Same(group, group.SetNonStandard(true)); Assert.True(group.IsNonStandard); Assert.Equal("Yes", group.NonStandard);
        Assert.Same(group, group.SetNonStandard(false)); Assert.False(group.IsNonStandard); Assert.Null(group.NonStandard);
        Assert.Same(group, group.SetHasNoData(true)); Assert.True(group.HasNoData); Assert.Equal("Yes", group.HasNoDataString);
        Assert.Same(group, group.SetHasNoData(false)); Assert.False(group.HasNoData); Assert.Null(group.HasNoDataString);
        group.NonStandard = group.HasNoDataString = "yes";
        Assert.False(group.IsNonStandard); Assert.False(group.HasNoData);
    }

    [Fact]
    public void KeyVariablePositionsSupportUnnamedDatasetKeys()
    {
        var study = new Study();
        var group = new ItemGroup().SetKeys("USUBJID,SEQ"); study.SetItemGroup(group);
        Assert.Equal(1, study.GetKeyVariablePosition(null, "USUBJID"));
        Assert.Equal(2, study.GetKeyVariablePosition(null, "SEQ"));
        Assert.Null(study.GetKeyVariablePosition(null, null));
        Assert.Null(study.GetKeyVariablePosition("MISSING", "USUBJID"));
    }

    [Fact]
    public void ItemOrderSortingAcceptsJavaUnicodeDigitsAndLeavesInvalidGroupsUnsorted()
    {
        var group = new ItemGroup { Name = "LB" };
        var later = new Item { Name = "LATER", Order = "１２" };
        var earlier = new Item { Name = "EARLIER", Order = "٢" };
        var tied = new Item { Name = "TIED", Order = "2" };
        group.AddAll([later, earlier, tied]);
        group.SortItemsByOrder();
        Assert.Equal(new[] { earlier, tied, later }, group.GetItems());
        Assert.Equal(0, Item.ByOrderComparer.Compare(earlier, tied));
        earlier.KeySequence = later.KeySequence = tied.KeySequence = 1;
        Assert.Equal(new[] { earlier, tied, later }, Pinnacle21.Define.Util.KeyVariableUtils.GetKeyVariableItems(new Study(), group));
        Assert.True(Item.ByOrderComparer.Compare(later, new Item { Order = "13" }) < 0);
        Assert.True(Item.ByOrderComparer.Compare(new Item { Order = "-٢١٤٧٤٨٣٦٤٨" }, earlier) < 0);
        Assert.True(Item.ByOrderComparer.Compare(new Item { Order = "٢١٤٧٤٨٣٦٤٨" }, later) > 0);
        var invalid = new Item { Name = "INVALID", Order = "-1" };
        group.Add(invalid);
        group.SortItemsByOrder();
        Assert.Equal(new[] { earlier, tied, later, invalid }, group.GetItems());
        var overflow = new ItemGroup(); overflow.Add(new Item { Name = "OVERFLOW", Order = "٢١٤٧٤٨٣٦٤٨" });
        overflow.SortItemsByOrder();
        overflow.Add(new Item { Name = "OTHER", Order = "1" });
        Assert.Throws<FormatException>(overflow.SortItemsByOrder);
        Assert.Empty(overflow.GetItems());
    }

    [Fact]
    public void StudyPropertyMapsKeepRawNullableKeysAndValuesAndLiveMutableIdentity()
    {
        var study = new Study(); var properties = study.Properties;
        Assert.Same(properties, study.Properties); Assert.False(study.HasProperties);
        study.SetProperty(null!, " Null key ");
        study.SetProperty(" Raw ", "\u001f Value \u001f");
        study.SetProperty("Empty", null);
        Assert.True(study.HasProperties); Assert.Equal(" Null key ", study.GetProperty(null!));
        Assert.Equal("\u001f Value \u001f", study.GetProperty(" Raw "));
        Assert.Null(study.GetProperty("Raw")); Assert.Null(study.GetProperty("Empty"));
        Assert.True(properties.ContainsKey("Empty")); Assert.False(properties.ContainsKey("Missing"));
        Assert.Null(study.GetProperty("Missing")); Assert.Null(new Study().GetProperty(null!));
        properties[null!] = null; Assert.True(properties.TryGetValue(null!, out var value)); Assert.Null(value);
        properties["Added"] = "Live"; Assert.Equal("Live", study.GetProperty("Added"));
        properties.Clear(); Assert.False(study.HasProperties);
    }

    [Fact]
    public void StudyPropertyMapReplacementKeepsPositionAndReinsertionMovesToTheEnd()
    {
        var study = new Study(); var properties = study.Properties;
        study.SetProperty("A", "First"); study.SetProperty("B", "Second"); study.SetProperty("C", "Third");
        study.SetProperty("B", "Replacement");
        Assert.Equal(new[] { "A", "B", "C" }, properties.Keys);
        Assert.True(properties.Remove("B")); study.SetProperty("D", "Fourth");
        study.SetProperty("B", "Reinserted");
        Assert.Equal(new[] { "A", "C", "D", "B" }, properties.Keys);
        Assert.Equal(new[] { "First", "Third", "Fourth", "Reinserted" }, properties.Values);
    }

    [Fact]
    public void StudyPropertyMapKeysAndValuesAreLiveRemovalViewsWithNullSupport()
    {
        var study = new Study(); var properties = study.Properties;
        var keys = Assert.IsAssignableFrom<ICollection<string>>(properties.Keys); var values = Assert.IsAssignableFrom<ICollection<string?>>(properties.Values);
        study.SetProperty(null!, null); study.SetProperty("A", "Shared"); study.SetProperty("B", "Shared");
        Assert.Equal(new string[] { null!, "A", "B" }, keys); Assert.Equal(new string?[] { null, "Shared", "Shared" }, values);
        Assert.True(keys.Remove(null!)); Assert.False(properties.ContainsKey(null!));
        Assert.True(values.Remove("Shared")); Assert.False(properties.ContainsKey("A")); Assert.True(properties.ContainsKey("B"));
        Assert.False(values.Remove(null)); Assert.False(keys.Remove("Missing"));
        Assert.Throws<NotSupportedException>(() => keys.Add("Unsupported"));
        Assert.Throws<NotSupportedException>(() => values.Add("Unsupported"));
        study.SetProperty("C", "Last"); Assert.Equal(2, keys.Count); Assert.Equal(2, values.Count);
        values.Clear(); Assert.Empty(keys); Assert.False(study.HasProperties);
        study.SetProperty("D", "One"); keys.Clear(); Assert.Empty(values);
    }

    [Fact]
    public void StudyPropertyMapCollectionOperationsAndGenericComparisonsIncludeNullEntries()
    {
        var study = new Study(); var properties = Assert.IsAssignableFrom<IDictionary<string, string?>>(study.Properties);
        properties.Add(null!, null); properties.Add("A", "Value");
        Assert.False(properties.IsReadOnly);
        Assert.Throws<ArgumentException>(() => properties.Add(null!, "Duplicate"));
        Assert.True(properties.Contains(new KeyValuePair<string, string?>(null!, null)));
        Assert.False(properties.Remove(new KeyValuePair<string, string?>(null!, "Different")));
        Assert.False(properties.TryGetValue("Missing", out var missing)); Assert.Null(missing);
        Assert.Throws<KeyNotFoundException>(() => properties["Missing"]);
        var copy = new KeyValuePair<string, string?>[3]; properties.CopyTo(copy, 1);
        Assert.Equal(new KeyValuePair<string, string?>(null!, null), copy[1]);
        Assert.Equal(new KeyValuePair<string, string?>("A", "Value"), copy[2]);
        var other = new Study(); other.SetProperty("A", "Value"); other.SetProperty(null!, null);
        Assert.True(new Pinnacle21.Define.Util.GenericComparator<Study>().Compare(study, other));
        Assert.All(study.Properties, pair => Assert.Equal(pair.Value, other.GetProperty(pair.Key)));
        other.SetProperty(null!, "Changed"); Assert.NotEqual(study.GetProperty(null), other.GetProperty(null));
        Assert.Throws<NullReferenceException>(() => new Pinnacle21.Define.Util.GenericComparator<Study>(true).Compare(study, other));
        Assert.True(properties.Remove(new KeyValuePair<string, string?>(null!, null))); Assert.False(properties.ContainsKey(null!));
        var readOnly = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string?>>(study.Properties);
        Assert.Equal("Value", readOnly["A"]); Assert.Single(readOnly.Keys); Assert.Single(readOnly.Values);
    }

    [Fact]
    public void StudyPropertyMapNongenericDictionaryKeepsNullKeysLiveViewsAndCopySemantics()
    {
        var study = new Study(); var map = Assert.IsAssignableFrom<System.Collections.IDictionary>(study.Properties);
        var keys = map.Keys; var values = map.Values;
        map.Add(null!, "Null key"); map["A"] = null;
        Assert.True(map.Contains(null!)); Assert.Null(map["Missing"]); Assert.Null(map[42]);
        Assert.Equal(new object[] { null!, "A" }, keys.Cast<object>());
        Assert.Equal(new object?[] { "Null key", null }, values.Cast<object?>());
        Assert.Same(keys, map.Keys); Assert.Same(values, map.Values);
        Assert.False(map.IsFixedSize); Assert.False(map.IsReadOnly); Assert.False(map.IsSynchronized);
        Assert.Same(map, map.SyncRoot); Assert.Same(map, keys.SyncRoot); Assert.Same(map, values.SyncRoot);
        Assert.Throws<ArgumentException>(() => map.Add(42, "Value"));
        Assert.Throws<ArgumentException>(() => map["A"] = 42);
        map.Remove(42); Assert.Equal(2, map.Count);
        var iterator = map.GetEnumerator(); Assert.True(iterator.MoveNext()); Assert.Null(iterator.Key); Assert.Equal("Null key", iterator.Value);
        Assert.Equal(new System.Collections.DictionaryEntry(null!, "Null key"), iterator.Entry); Assert.Equal(iterator.Entry, iterator.Current);
        var copy = new System.Collections.DictionaryEntry[2]; map.CopyTo(copy, 0);
        Assert.Null(copy[0].Key); Assert.Equal("Null key", copy[0].Value); Assert.Equal("A", copy[1].Key); Assert.Null(copy[1].Value);
        var keyCopy = new object[2]; keys.CopyTo(keyCopy, 0); Assert.Equal(new object[] { null!, "A" }, keyCopy);
        var valueCopy = new object?[2]; values.CopyTo(valueCopy, 0); Assert.Equal(new object?[] { "Null key", null }, valueCopy);
        map.Remove(null!); Assert.Single(keys); Assert.Single(values);
        map.Clear(); Assert.Empty(keys); Assert.Empty(values);
    }

    [Fact]
    public void RulePropertiesAreLiveReadOnlyViewsAndBuildersRejectUnsetMaps()
    {
        var properties = new Dictionary<string, string?> { ["Min"] = "1" };
        var rule = Rule.NewBuilder().SetProperties(properties).Build();
        properties["Min"] = "2"; Assert.Equal("2", rule.Properties["Min"]);
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, string?>)rule.Properties)["Min"] = "3");
        Assert.Throws<ArgumentNullException>(() => Rule.NewBuilder().Build());
        Assert.Empty(new Rule(null, null, null, null, null, null, null, null, null, null).Properties);
    }

    [Fact]
    public void GenericComparisonsIgnoreComputedPropertiesAndBoxedIntegerFields()
    {
        var comparer = new Pinnacle21.Define.Util.GenericComparator<ItemGroup>();
        Assert.Throws<NullReferenceException>(() => comparer.Compare(new ItemGroup(), new ItemGroup()));
        var first = new ItemGroup { Name = "DM" }; var second = new ItemGroup { Name = "DM" };
        first.SetKeys("USUBJID"); second.Subcategories.Add("Different");
        Assert.Throws<NullReferenceException>(() => comparer.Compare(first, second));
        Assert.Empty(comparer.Differences);
        var itemComparer = new Pinnacle21.Define.Util.GenericComparator<Item>();
        Assert.Throws<NullReferenceException>(() => itemComparer.Compare(new Item { KeySequence = 1 }, new Item { KeySequence = 2 }));
        Assert.Empty(itemComparer.Differences);
        Assert.Throws<NullReferenceException>(() => new Pinnacle21.Define.Util.GenericComparator<ItemGroup>(true).Compare(first, second));
        var populated = new CodeList(); populated.Put(new CodeListItem { CodedValue = "A" });
        Assert.Throws<NullReferenceException>(() => new Pinnacle21.Define.Util.GenericComparator<CodeList>().Compare(populated, new CodeList()));
        Assert.Throws<NullReferenceException>(() => new Pinnacle21.Define.Util.GenericComparator<CodeList>(true).Compare(populated, new CodeList()));
        Assert.False(new Pinnacle21.Define.Util.GenericComparator<ValueList>().Compare(new ValueList { Oid = "FIRST" }, new ValueList { Oid = "SECOND" }));
        var study = new Study(); study.SetCodeList(populated);
        Assert.True(new Pinnacle21.Define.Util.GenericComparator<Study>().Compare(study, new Study()));
        Assert.Throws<NullReferenceException>(() => new Pinnacle21.Define.Util.GenericComparator<Study>(true).Compare(study, new Study()));
    }

    [Theory]
    [InlineData(typeof(CodeList), false, "external")]
    [InlineData(typeof(CodeList), true, "external")]
    [InlineData(typeof(Item), false, "nonStandard")]
    [InlineData(typeof(Item), true, "nonStandard")]
    [InlineData(typeof(ItemGroup), false, "oid")]
    [InlineData(typeof(ItemGroup), true, "keys")]
    [InlineData(typeof(RuleRef), false, "active")]
    [InlineData(typeof(RuleRef), true, "active")]
    [InlineData(typeof(Rule), false, "ignoringContext")]
    [InlineData(typeof(Rule), true, "ignoringContext")]
    [InlineData(typeof(Rule.Builder), false, "name")]
    [InlineData(typeof(Standard), false, "CONTROLLED_TERMINOLOGY_TYPE")]
    [InlineData(typeof(ExcelRecord), false, "YES_LITERAL")]
    [InlineData(typeof(DefineVersion), false, "MAJOR_PART")]
    [InlineData(typeof(ResultDisplay), false, "oid")]
    [InlineData(typeof(Study), true, "identifiedKeyVariables")]
    [InlineData(typeof(ValueList), true, "itemsByOid")]
    public void GenericComparisonsPreserveJavaMissingGetterDiagnosticsAndNullPointerFailures(Type type, bool includeMaps, string field)
    {
        object Create() => type == typeof(RuleRef) ? new RuleRef(null, null)
            : type == typeof(Rule) ? new Rule(null, null, null, null, null, null, null, null, null, null)
            : type == typeof(Rule.Builder) ? Rule.NewBuilder() : Activator.CreateInstance(type)!;
        var comparer = new Pinnacle21.Define.Util.GenericComparator<object>(includeMaps);
        var previous = Console.Out; using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            Assert.Throws<NullReferenceException>(() => comparer.Compare(Create(), Create()));
        }
        finally { Console.SetOut(previous); }
        Assert.Contains("Getter not found for field: " + field, output.ToString());
        Assert.Empty(comparer.Differences);
    }

    [Fact]
    public void GenericComparisonFailuresRetainOnlyDifferencesBeforeTheJavaMissingGetter()
    {
        var codelists = new Pinnacle21.Define.Util.GenericComparator<CodeList>(true);
        var first = new CodeList { Name = "First", IsExtensible = true, IsExternal = true };
        Assert.Throws<NullReferenceException>(() => codelists.Compare(first, new CodeList { Name = "Second" }));
        Assert.Equal(new[] { "Expected name: First\n  Actual name: Second\n", "Expected isExtensible: true\n  Actual isExtensible: false\n" }, codelists.Differences);
        Assert.Throws<NullReferenceException>(() => codelists.Compare(first, first)); Assert.Empty(codelists.Differences);
        var items = new Pinnacle21.Define.Util.GenericComparator<Item>();
        Assert.Throws<NullReferenceException>(() => items.Compare(new Item { Oid = "IT.A", AssignedNullString = "Yes", IsCoreAllowed = true }, new Item { Oid = "IT.B" }));
        Assert.Equal("Expected OID: IT.A\n  Actual OID: IT.B\n", Assert.Single(items.Differences));
        var rules = new Pinnacle21.Define.Util.GenericComparator<Rule>();
        Assert.Throws<NullReferenceException>(() => rules.Compare(new Rule("A", null, null, null, null, null, null, null, true, true), new Rule("B", null, null, null, null, null, null, null, false, false)));
        Assert.Equal(new[] { "Expected name: A\n  Actual name: B\n", "Expected isMetadata: true\n  Actual isMetadata: false\n" }, rules.Differences);
    }

    [Fact]
    public void GenericComparisonMapsReadJavaGetterCollectionsRatherThanInternalIndexes()
    {
        var study = new Study(); var same = new Study(); var shared = new CodeList();
        study.SetCodeList("A", shared); same.SetCodeList("B", shared);
        var comparer = new Pinnacle21.Define.Util.GenericComparator<Study>(true);
        Assert.Throws<NullReferenceException>(() => comparer.Compare(study, same)); Assert.Empty(comparer.Differences);
        same.SetCodeList("B", new CodeList());
        Assert.Throws<NullReferenceException>(() => comparer.Compare(study, same));
        Assert.StartsWith("Expected codeLists: ", Assert.Single(comparer.Differences));
        var first = new ValueList("LB", "LBORRES"); var second = new ValueList("LB", "LBORRES");
        var sharedItem = new Item { WhereClauseOid = "WC.ALT" }; first.Add(sharedItem); second.Add(sharedItem);
        var lists = new Pinnacle21.Define.Util.GenericComparator<ValueList>(true);
        Assert.Throws<NullReferenceException>(() => lists.Compare(first, second)); Assert.Empty(lists.Differences);
        second.Add(new Item { WhereClauseOid = "WC.ALT" });
        Assert.Throws<NullReferenceException>(() => lists.Compare(first, second));
        Assert.StartsWith("Expected items: ", Assert.Single(lists.Differences));
    }

    [Fact]
    public void GenericComparisonDeclaredStringFieldsFollowJavaGetterAndFieldOrder()
    {
        var comparer = new Pinnacle21.Define.Util.GenericComparator<CodeListItem>();
        Assert.False(comparer.Compare(new CodeListItem { CodedValue = "A", Order = "1", PreferredTerm = "First", Definition = "Left" }, new CodeListItem { CodedValue = "B", Order = "2", PreferredTerm = "Second", Definition = "Right" }));
        Assert.Equal(new[] { "Expected codedValue: A\n  Actual codedValue: B\n", "Expected order: 1\n  Actual order: 2\n", "Expected definition: Left\n  Actual definition: Right\n", "Expected preferredTerm: First\n  Actual preferredTerm: Second\n" }, comparer.Differences);
        var methods = new Pinnacle21.Define.Util.GenericComparator<Method>();
        Assert.False(methods.Compare(new Method { LastPage = "2", FirstPage = "1", RowNum = 1, Id = 1 }, new Method { LastPage = "4", FirstPage = "3", RowNum = 2, Id = 2 }));
        Assert.Equal(new[] { "Expected lastPage: 2\n  Actual lastPage: 4\n", "Expected firstPage: 1\n  Actual firstPage: 3\n" }, methods.Differences);
        Assert.True(new Pinnacle21.Define.Util.GenericComparator<MappedBeanModel>().Compare(new MappedBeanModel { Id = 1, RowNum = 1 }, new MappedBeanModel { Id = 2, RowNum = 2 }));
    }

    [Theory]
    [InlineData(typeof(Comment), "Oid Description DocumentOid Pages LastPage FirstPage", "oid description documentOid pages lastPage firstPage")]
    [InlineData(typeof(Method), "Oid Name Type Description Language DocumentOid Pages LastPage FirstPage ExpressionContext ExpressionCode", "oid name type description language documentOid pages lastPage firstPage expressionContext expressionCode")]
    [InlineData(typeof(Pinnacle21.Define.Models.Dictionary), "Oid Name DataType DictionaryName Version CommentOid", "oid name dataType dictionary version commentOid")]
    [InlineData(typeof(Document), "Oid Title Href", "oid title href")]
    [InlineData(typeof(DocumentReference), "DocumentId Pages", "documentId pages")]
    [InlineData(typeof(Description), "Language Text", "language text")]
    [InlineData(typeof(RangeCheck), "ItemGroupOid ItemOid Comparator", "itemGroupOid itemOid comparator")]
    [InlineData(typeof(WhereClause), "Oid CommentOid", "oid commentOid")]
    [InlineData(typeof(AnalysisResult), "Oid ParameterOid ParamcdDataset AnalysisReason AnalysisPurpose", "oid parameterOid paramcdDataset analysisReason analysisPurpose")]
    [InlineData(typeof(AnalysisDatasets), "CommentOid", "commentOid")]
    [InlineData(typeof(ProgrammingCode), "Context Code", "context code")]
    [InlineData(typeof(ValueList), "Oid SourceItemGroupName SourceItemName", "oid sourceItemGroupName sourceItemName")]
    [InlineData(typeof(Study), "Name Description Protocol StandardName StandardVersion DefineVersion BaseStandardName BaseStandardVersion Publisher Language CommentOid SdtmCtVersion AdamCtVersion SendCtVersion", "name description protocol standardName standardVersion defineVersion baseStandardName baseStandardVersion publisher language commentOid sdtmCtVersion adamCtVersion sendCtVersion")]
    public void GenericComparisonsSelectEveryReachableJavaStringFieldInDeclarationOrder(Type type, string properties, string fields)
    {
        var first = Activator.CreateInstance(type)!; var second = Activator.CreateInstance(type)!;
        var propertyNames = properties.Split(' '); var fieldNames = fields.Split(' ');
        for (var index = 0; index < propertyNames.Length; index++)
        {
            var property = type.GetProperty(propertyNames[index])!;
            property.SetValue(first, "Left" + index); property.SetValue(second, "Right" + index);
        }
        if (first is MappedBeanModel left && second is MappedBeanModel right)
        {
            left.Id = 1; right.Id = 2; left.RowNum = 1; right.RowNum = 2;
        }
        var comparer = new Pinnacle21.Define.Util.GenericComparator<object>();
        Assert.False(comparer.Compare(first, second));
        Assert.Equal(fieldNames.Select((field, index) => $"Expected {field}: Left{index}\n  Actual {field}: Right{index}\n"), comparer.Differences);
    }

    [Fact]
    public void GenericComparisonsSkipJavaObjectListAndSetFieldsEvenWhenMapsAreIncluded()
    {
        var models = new (object First, object Second)[]
        {
            (new AnalysisVariable { Item = new Item() }, new AnalysisVariable()),
            (new AnalysisDataset { ItemGroup = new ItemGroup() }.Add(new AnalysisVariable()), new AnalysisDataset()),
            (new Documentation { Description = new Description { Text = "Different" } }.AddDocumentReference(new DocumentReference()), new Documentation()),
            (new ProgrammingCode { DocumentReference = new DocumentReference() }, new ProgrammingCode()),
            (new DocumentReference { Document = new Document() }, new DocumentReference()),
            (new RangeCheck().AddValue("Different"), new RangeCheck()),
            (new WhereClause().Add(new RangeCheck()), new WhereClause()),
            (new AnalysisResult { Description = new Description { Text = "Different" } }, new AnalysisResult()),
            (new CodeListItem().SetSynonyms(["Different"]), new CodeListItem())
        };
        foreach (var (first, second) in models)
        {
            var comparer = new Pinnacle21.Define.Util.GenericComparator<object>(true);
            Assert.True(comparer.Compare(first, second)); Assert.Empty(comparer.Differences);
        }
        var prototypes = new Pinnacle21.Define.Util.GenericComparator<Prototype>();
        Assert.False(prototypes.Compare(new Prototype("IG.LB", "LB", "USUBJID"), new Prototype(null, null, null)));
        Assert.Equal(new[] { "Expected itemGroupOID: IG.LB\n  Actual itemGroupOID: null\n", "Expected datasetName: LB\n  Actual datasetName: null\n", "Expected keyVariables: USUBJID\n  Actual keyVariables: null\n" }, prototypes.Differences);
    }

    [Fact]
    public void GenericComparisonsInspectDeclaredFieldsAndCallPublicGettersForCustomBeans()
    {
        var comparer = new Pinnacle21.Define.Util.GenericComparator<ComparatorBean>();
        Assert.True(comparer.Compare(new ComparatorBean("Same", 1, true, 1, 1), new ComparatorBean("Same", 1, true, 2, 2)));
        Assert.Empty(comparer.Differences);
        Assert.False(comparer.Compare(new ComparatorBean("Left", 1, true, 1, 1), new ComparatorBean("Right", 2, false, 1, 1)));
        Assert.Equal(new[] { "Expected text: Left\n  Actual text: Right\n", "Expected count: 1\n  Actual count: 2\n", "Expected isEnabled: true\n  Actual isEnabled: false\n" }, comparer.Differences);
        var computed = new Pinnacle21.Define.Util.GenericComparator<ComparatorComputedGetter>();
        Assert.True(computed.Compare(new ComparatorComputedGetter("left"), new ComparatorComputedGetter("right")));
        Assert.Empty(computed.Differences);
        var inherited = new Pinnacle21.Define.Util.GenericComparator<ComparatorDerivedGetter>();
        Assert.True(inherited.Compare(new ComparatorDerivedGetter("Same"), new ComparatorDerivedGetter("Same")));
    }

    [Theory]
    [InlineData(typeof(ComparatorMissingGetter))]
    [InlineData(typeof(ComparatorMissingBooleanGetter))]
    [InlineData(typeof(ComparatorStaticField))]
    public void GenericComparisonsDoNotSilentlySkipCustomFieldsWithMissingGetters(Type type)
    {
        var comparer = new Pinnacle21.Define.Util.GenericComparator<object>();
        Assert.Throws<NullReferenceException>(() => comparer.Compare(Activator.CreateInstance(type)!, Activator.CreateInstance(type)!));
        Assert.Empty(comparer.Differences);
    }

    [Fact]
    public void GenericComparisonsOnlySelectMapInterfacesAndCompareGetterMapsStructurally()
    {
        var first = new ComparatorMapBean(); var second = new ComparatorMapBean();
        first.Entries["A"] = "Value"; second.Entries["A"] = "Value";
        Assert.True(new Pinnacle21.Define.Util.GenericComparator<ComparatorMapBean>(true).Compare(first, second));
        second.Entries["A"] = "Changed";
        Assert.True(new Pinnacle21.Define.Util.GenericComparator<ComparatorMapBean>().Compare(first, second));
        var comparer = new Pinnacle21.Define.Util.GenericComparator<ComparatorMapBean>(true);
        Assert.False(comparer.Compare(first, second));
        Assert.Equal("Expected entries: {A=Value}\n  Actual entries: {A=Changed}\n", Assert.Single(comparer.Differences));
        var concrete = new ComparatorConcreteMapBean(); concrete.Entries["A"] = "Value";
        Assert.True(new Pinnacle21.Define.Util.GenericComparator<ComparatorConcreteMapBean>(true).Compare(concrete, new ComparatorConcreteMapBean()));
        var auto = new Pinnacle21.Define.Util.GenericComparator<ComparatorAutoBean>();
        Assert.False(auto.Compare(new ComparatorAutoBean { Text = "A", IsEnabled = true }, new ComparatorAutoBean { Text = "B" }));
        Assert.Equal(new[] { "Expected text: A\n  Actual text: B\n", "Expected isEnabled: true\n  Actual isEnabled: false\n" }, auto.Differences);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GenericComparisonsInspectOnlyTheDeclaredFieldsOfJavaMetadataEnumConstantSubclasses(bool includeMaps)
    {
        var comparer = new Pinnacle21.Define.Util.GenericComparator<DefineMetadata>(includeMaps);
        foreach (var metadata in new[] { DefineMetadata.V1, DefineMetadata.V2, DefineMetadata.V2_1 })
        {
            Assert.True(comparer.Compare(metadata, metadata)); Assert.Empty(comparer.Differences);
        }
        var exception = Assert.Throws<InvalidOperationException>(() => comparer.Compare(DefineMetadata.V1, DefineMetadata.V2));
        Assert.Equal("Classes are not of the same type", exception.Message); Assert.Empty(comparer.Differences);
    }

    [Fact]
    public void GenericComparisonsSkipMapGetterLookupWhenMapsAreExcluded()
    {
        var comparer = new Pinnacle21.Define.Util.GenericComparator<ComparatorAmbiguousMapGetter>();
        Assert.True(comparer.Compare(new ComparatorAmbiguousMapGetter(), new ComparatorAmbiguousMapGetter()));
        Assert.Empty(comparer.Differences);
    }

    [Fact]
    public void GenericComparisonsFindInheritedPublicStaticGetters()
    {
        var comparer = new Pinnacle21.Define.Util.GenericComparator<ComparatorInheritedStaticGetter>();
        Assert.True(comparer.Compare(new ComparatorInheritedStaticGetter(), new ComparatorInheritedStaticGetter()));
        Assert.Empty(comparer.Differences);
    }

    private class ComparatorStaticGetterBase
    {
        public static string GetText() => "Inherited";
    }
    private sealed class ComparatorInheritedStaticGetter : ComparatorStaticGetterBase
    {
        public const string Text = "Stored";
    }

    private sealed class ComparatorAmbiguousMapGetter
    {
        private readonly IDictionary<string, string?> entries = new Dictionary<string, string?>();
        public IDictionary<string, string?> GetEntries() => entries;
        public IDictionary<string, string?> GetEntries<T>() => entries;
    }

    private class ComparatorBaseBean
    {
        public string? BaseText { get; set; }
    }
    private sealed class ComparatorBean : ComparatorBaseBean
    {
        private readonly string text;
        private readonly int count;
        private readonly bool isEnabled;
        private readonly int? boxedCount;
        public ComparatorBean(string text, int count, bool isEnabled, int? boxedCount, int inheritedValue)
        {
            this.text = text; this.count = count; this.isEnabled = isEnabled; this.boxedCount = boxedCount; BaseText = inheritedValue.ToString(CultureInfo.InvariantCulture);
        }
        public string GetText() => text;
        public int GetCount() => count;
        public bool IsEnabled() => isEnabled;
        public int? GetBoxedCount() => boxedCount;
    }
    private sealed class ComparatorComputedGetter(string text)
    {
        private readonly string text = text;
        public string GetText() => this.text.Length > 0 ? "Normalized" : "";
    }
    private class ComparatorGetterBase
    {
        public string GetText() => "Inherited";
    }
    private sealed class ComparatorDerivedGetter(string text) : ComparatorGetterBase
    {
        private readonly string text = text;
        public string StoredText() => this.text;
    }
    private sealed class ComparatorMissingGetter
    {
        private readonly string text = "Value";
        public string ReadText() => text;
    }
    private sealed class ComparatorMissingBooleanGetter
    {
        private readonly bool enabled = true;
        public bool IsEnabled() => enabled;
    }
    private sealed class ComparatorStaticField
    {
        public const string Value = "Constant";
    }
    private sealed class ComparatorMapBean
    {
        private readonly IDictionary<string, string?> entries = new Dictionary<string, string?>();
        public IDictionary<string, string?> Entries => entries;
    }
    private sealed class ComparatorConcreteMapBean
    {
        private readonly Dictionary<string, string?> entries = [];
        public Dictionary<string, string?> Entries => entries;
    }
    private sealed class ComparatorAutoBean
    {
        public string? Text { get; set; }
        public bool IsEnabled { get; set; }
    }

    [Fact]
    public void GenericComparisonReadonlyMapGettersCompareGenericOnlyMapsAndNestedValuesStructurally()
    {
        var first = new ComparatorReadonlyMapBean("Value"); var second = new ComparatorReadonlyMapBean("Value");
        var comparer = new Pinnacle21.Define.Util.GenericComparator<ComparatorReadonlyMapBean>(true);
        Assert.True(comparer.Compare(first, second)); Assert.Empty(comparer.Differences);
        Assert.False(comparer.Compare(first, new ComparatorReadonlyMapBean("Changed")));
        Assert.Equal("Expected entries: {Nested={A=Value}}\n  Actual entries: {Nested={A=Changed}}\n", Assert.Single(comparer.Differences));
    }
    private sealed class ComparatorReadonlyMapBean(string value)
    {
        private readonly IReadOnlyDictionary<string, object?> entries = new ComparatorReadonlyMap([new("Nested", new ComparatorReadonlyMap([new("A", value)]))]);
        public IReadOnlyDictionary<string, object?> Entries => entries;
    }
    private sealed class ComparatorReadonlyMap(KeyValuePair<string, object?>[] entries) : IReadOnlyDictionary<string, object?>
    {
        public object? this[string key] => entries.First(pair => pair.Key == key).Value;
        public IEnumerable<string> Keys => entries.Select(pair => pair.Key);
        public IEnumerable<object?> Values => entries.Select(pair => pair.Value);
        public int Count => entries.Length;
        public bool ContainsKey(string key) => entries.Any(pair => pair.Key == key);
        public bool TryGetValue(string key, out object? value) { value = ContainsKey(key) ? this[key] : null; return ContainsKey(key); }
        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => ((IEnumerable<KeyValuePair<string, object?>>)entries).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void GenericComparisonDiagnosticsRenderJavaNullTextAndKeepLiveViews()
    {
        var comparer = new Pinnacle21.Define.Util.GenericComparator<Description>();
        var view = comparer.Differences;
        Assert.False(comparer.Compare(new Description { Text = "Expected" }, new Description()));
        Assert.Equal("Expected text: Expected\n  Actual text: null\n", Assert.Single(view));
        Assert.True(comparer.Compare(null, null));
        Assert.Single(view);
        var exception = Assert.Throws<InvalidOperationException>(() => comparer.Compare(new Description(), null));
        Assert.Equal("Actual is null", exception.Message); Assert.Single(view);
        Assert.False(comparer.Compare(new Description(), new Description { Text = "Actual" }));
        Assert.Equal("Expected text: null\n  Actual text: Actual\n", Assert.Single(view));
        Assert.True(comparer.Compare(new Description(), new Description()));
        Assert.Empty(view);
        Assert.Throws<NotSupportedException>(() => ((ICollection<string>)view).Add("Changed"));
    }

    [Fact]
    public void CodelistsPreserveNullTermInsertionPositionAndReplacementSemantics()
    {
        var list = new CodeList();
        var unnamed = new CodeListItem(); var named = new CodeListItem { CodedValue = "A" }; var replacement = new CodeListItem { DecodedValue = "Replacement" };
        list.Put(unnamed); list.Put(named); list.Put(replacement);
        Assert.Equal(new[] { replacement, named }, list.GetCodelistItems());
        Assert.Same(replacement, list.GetItem(null));
        Assert.Same(named, list.GetItem("A"));
        var snapshot = list.GetCodelistItems(); snapshot.Clear();
        Assert.Equal(2, list.GetCodelistItems().Count);
    }

    [Fact]
    public void TerminologyItemsPreserveUnsetVersusAssignedNullSynonymsAndSharedLists()
    {
        var term = new CodeListItem();
        Assert.Null(term.Synonyms);
        term.Synonyms = null;
        Assert.Empty(term.Synonyms!);
        var synonyms = new List<string> { " First ", "Second" }; term.Synonyms = synonyms;
        Assert.Same(synonyms, term.Synonyms);
        synonyms.Add("Third"); Assert.Equal(3, term.Synonyms!.Count);
        term.PreferredTerm = "\u001fPreferred\u001f"; term.Definition = "\u2003Definition\u2003";
        Assert.Equal("Preferred", term.PreferredTerm); Assert.Equal("\u2003Definition\u2003", term.Definition);
        foreach (var property in new[] { nameof(CodeListItem.PreferredTerm), nameof(CodeListItem.Definition), nameof(CodeListItem.Synonyms) })
            Assert.True(Attribute.IsDefined(typeof(CodeListItem).GetProperty(property)!, typeof(Pinnacle21.Define.Models.Annotations.TerminologyAttribute)));
        var list = new CodeList().SetNonStandard(true);
        Assert.True(list.IsNonStandard); Assert.Equal("Yes", list.NonStandard);
        list.SetNonStandard(false); Assert.False(list.IsNonStandard); Assert.Null(list.NonStandard);
    }

    [Fact]
    public void XmlBodyAndArmParsersAcceptUnqualifiedOdmRoots()
    {
        var study = new XMLParser(XDocument.Parse("""
            <ODM xmlns:odm="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0" xmlns:arm="http://www.cdisc.org/ns/arm/v1.0" xmlns:val="http://www.opencdisc.org/schema/validator">
              <odm:Study><odm:GlobalVariables><odm:StudyName>Example</odm:StudyName></odm:GlobalVariables><odm:MetaDataVersion>
                <odm:ItemGroupDef OID="IG.AD" Name="AD"><odm:ItemRef ItemOID="IT.AD.PARAMCD"/></odm:ItemGroupDef>
                <odm:ItemDef OID="IT.AD.PARAMCD" Name="PARAMCD"/>
                <val:Properties><val:Property Name="custom" Value="enabled"/></val:Properties>
                <arm:AnalysisResultDisplays><arm:ResultDisplay OID="RD.DISPLAY" Name="Display"><arm:AnalysisResult OID="AR.RESULT" ParameterOID="IT.AD.PARAMCD"/></arm:ResultDisplay></arm:AnalysisResultDisplays>
              </odm:MetaDataVersion></odm:Study>
            </ODM>
            """)).Parse();
        Assert.Equal("Example", study.Name);
        Assert.Equal("PARAMCD", Assert.Single(Assert.Single(study.GetItemGroups()).GetItems()).Name);
        Assert.Equal("enabled", study.GetProperty("custom"));
        Assert.Equal("AD", Assert.Single(study.GetAnalysisResults()).ParamcdDataset);
    }

    [Fact]
    public void StudyModelMapsRetainNullKeysAndReplacementOrder()
    {
        var study = new Study();
        var unnamed = new ItemGroup { Oid = "UNNAMED" }; var named = new ItemGroup { Name = "DM" }; var replacement = new ItemGroup { Oid = "REPLACEMENT" };
        study.SetItemGroup(unnamed); study.SetItemGroup(named); study.SetItemGroup(replacement);
        Assert.Equal(new[] { replacement, named }, study.GetItemGroups());
        Assert.Same(replacement, study.GetItemGroup(null)); Assert.True(study.HasItemGroup(null));
        var list = new CodeList(); study.SetCodeList(list);
        Assert.Same(list, study.GetCodeList(null)); Assert.True(study.HasCodeList(null));
        study.RemoveCodelist(list); Assert.False(study.HasCodeList(null));
        var standard = new Standard(); study.SetStandard(null, standard); Assert.Same(standard, study.GetStandard(null)); Assert.True(study.HasStandard(null));
        var where = new WhereClause(); study.SetWhereClause(null, where); Assert.Same(where, study.GetWhereClause(null)); Assert.True(study.HasWhereClause(null));
        var document = new Pinnacle21.Define.Models.Document(); study.SetDocument(null, document); Assert.Same(document, study.GetDocument(null)); Assert.True(study.HasDocument(null));
        var comment = new Comment(); study.SetComment(null, comment); Assert.Same(comment, study.GetComment(null)); Assert.True(study.HasComment(null));
        var method = new Method(); study.SetMethod(null, method); Assert.Same(method, study.GetMethod(null)); Assert.True(study.HasMethod(null));
        var dictionary = new Pinnacle21.Define.Models.Dictionary(); study.SetDictionary(null, dictionary); Assert.Same(dictionary, study.GetDictionary(null)); Assert.True(study.HasDictionary(null));
        var rule = Rule.NewBuilder().SetProperties(new Dictionary<string, string?>()).Build(); study.SetRule(rule); Assert.Same(rule, study.GetRule(null));
        var prototype = new Prototype(null, null, null); study.SetPrototype(prototype); Assert.Same(prototype, Assert.Single(study.GetPrototypes()));
        var display = new Pinnacle21.Define.Models.Arm.ResultDisplay(); study.SetResultDisplay(null, display); Assert.Same(display, study.GetResultDisplay(null)); Assert.True(study.HasResultDisplay(null));
    }

    [Fact]
    public void StudyCodelistRemovalAndReinsertionAppendAfterSurvivingEntries()
    {
        var study = new Study();
        var unnamed = new CodeList(); var first = new CodeList { Oid = "FIRST" }; var second = new CodeList { Oid = "SECOND" };
        study.SetCodeList(unnamed); study.SetCodeList(first); study.SetCodeList(second);
        study.RemoveCodelist(unnamed); study.SetCodeList(unnamed);
        Assert.Equal(new[] { first, second, unnamed }, study.GetCodeLists());
        study.RemoveCodelist("FIRST"); study.SetCodeList(first);
        Assert.Equal(new[] { second, unnamed, first }, study.GetCodeLists());
        study.RemoveCodelist("MISSING");
        Assert.Equal(new[] { second, unnamed, first }, study.GetCodeLists());
    }

    [Fact]
    public void StudyAllCollectionIndexesPreserveJavaNullReplacementOrderAndSnapshots()
    {
        var study = new Study();
        var standardA = new Standard().SetName("A"); var standardB = new Standard().SetName("B");
        study.SetStandard("A", standardA); study.SetStandard(null, standardB); study.SetStandard("A", new Standard().SetName("A2"));
        Assert.Equal(new[] { "A2", "B" }, study.GetStandards().Select(value => value.Name));
        Assert.Same(standardB, study.GetStandard(null));

        var documentA = new Document { Oid = "A" }; var documentB = new Document { Oid = "B" };
        study.SetDocument("A", documentA); study.SetDocument(null, documentB); study.SetDocument("A", documentA);
        var documents = study.GetDocuments(); documents.Clear();
        Assert.Equal(new[] { documentA, documentB }, study.GetDocuments());
        Assert.Same(documentB, study.GetDocument(null));

        var comment = new Comment(); var method = new Method(); var dictionary = new Pinnacle21.Define.Models.Dictionary();
        study.SetComment(null, comment); study.SetMethod(null, method); study.SetDictionary(null, dictionary);
        Assert.Same(comment, study.GetComment(null)); Assert.Same(method, study.GetMethod(null)); Assert.Same(dictionary, study.GetDictionary(null));

        var rule = Rule.NewBuilder().SetId("RULE").SetProperties(new Dictionary<string, string?>()).Build();
        study.SetRule(rule); Assert.Same(rule, study.GetRule("RULE"));
        var prototype = new Prototype("IG", "LB", "USUBJID"); study.SetPrototype(prototype);
        Assert.Same(prototype, Assert.Single(study.GetPrototypes()));

        var where = new WhereClause(); var range = new RangeCheck();
        study.SetWhereClause(null, where); study.SetRangeCheck(null, null, null, null, null, range);
        Assert.Same(where, study.GetWhereClause(null)); Assert.True(study.HasWhereClause(null));
        Assert.Same(range, study.GetRangeCheck(null, null, null, null, null)); Assert.True(study.HasRangeCheck(null, null, null, null, null));

        var list = new ValueList("LB", "LBTESTCD"); var result = new AnalysisResult(); var display = new ResultDisplay();
        study.SetValueList("LB", "LBTESTCD", list); study.SetResultDisplay(null, display); study.SetAnalysisResult(null, null, result);
        Assert.Same(list, study.GetValueList("LB", "LBTESTCD")); Assert.Same(list, study.GetValueList(list.Oid));
        Assert.Same(display, study.GetResultDisplay(null)); Assert.Same(result, study.GetAnalysisResult(null, null));
        Assert.Equal(new[] { list }, study.GetValueLists()); Assert.Equal(new[] { display }, study.GetResultDisplays()); Assert.Equal(new[] { result }, study.GetAnalysisResults());
    }

    [Fact]
    public void StudyDocumentFiltersReturnSnapshotsAndUseCurrentDocumentTypes()
    {
        var study = new Study();
        var annotated = new Document { Type = DocumentType.AnnotatedCrf };
        var supplemental = new Document { Type = DocumentType.Supplemental };
        study.SetDocument("annotated", annotated); study.SetDocument("supplemental", supplemental);
        var annotatedSnapshot = study.GetAnnotatedCrfs(); var supplementalSnapshot = study.GetSupplementalDocuments();
        Assert.Equal(new[] { annotated }, annotatedSnapshot); Assert.Equal(new[] { supplemental }, supplementalSnapshot);
        annotatedSnapshot.Clear(); supplementalSnapshot.Clear();
        Assert.Single(study.GetAnnotatedCrfs()); Assert.Single(study.GetSupplementalDocuments());
        annotated.Type = DocumentType.Supplemental;
        Assert.Empty(study.GetAnnotatedCrfs()); Assert.Equal(new[] { annotated, supplemental }, study.GetSupplementalDocuments());
    }

    [Fact]
    public void StudyGetItemsUsesItemGroupThenValueListInsertionOrderAndSharedItems()
    {
        var study = new Study();
        var groupItem = new Item { Oid = "IT.GROUP", Name = "GROUP" };
        var listItem = new Item { Oid = "IT.LIST", WhereClauseOid = "WC" };
        var group = new ItemGroup(); group.Add(groupItem); study.SetItemGroup("DM", group);
        study.SetValueList("LB", "LBTESTCD", new ValueList("LB", "LBTESTCD").Add(listItem));
        Assert.Equal(new[] { groupItem, listItem }, study.GetItems());
        Assert.Same(groupItem, study.GetItemByOid("IT.GROUP")); Assert.Same(listItem, study.GetItemByOid("IT.LIST"));
        Assert.Null(study.GetItemByOid(null));
    }

    [Fact]
    public void StudyRoleCodelistIdsExposeSharedDistinctSetLikeJava()
    {
        var study = new Study();
        study.AddRoleCodelistOid("roles"); study.AddRoleCodelistOid("roles"); study.AddRoleCodelistOid(null!);
        Assert.Equal(2, study.RoleCodelistOids.Count); Assert.Contains("roles", study.RoleCodelistOids); Assert.Contains(null!, study.RoleCodelistOids);
        study.RoleCodelistOids.Remove("roles"); Assert.DoesNotContain("roles", study.RoleCodelistOids);
    }

    [Fact]
    public void XmlDefinitionsUseJavaNormalizedOidReplacementBeforeStudyIndexing()
    {
        var study = new XMLParser(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0"><Study><MetaDataVersion>
              <def:leaf ID="LF.FIRST"/><def:leaf ID="lf.first"><def:title>Replacement</def:title></def:leaf>
              <def:CommentDef OID="COM.FIRST"/><def:CommentDef OID="com.first"><Description><TranslatedText>Replacement</TranslatedText></Description></def:CommentDef>
              <MethodDef OID="MT.FIRST"/><MethodDef OID="mt.first" Name="Replacement"/>
              <CodeList OID="CL.FIRST"/><CodeList OID="cl.first"><ExternalCodeList Dictionary="MedDRA"/></CodeList>
              <ItemGroupDef OID="IG.FIRST" Name="FIRST"/><ItemGroupDef OID="IG.first" Name="SECOND"/>
            </MetaDataVersion></Study></ODM>
            """)).Parse(false);
        var document = Assert.Single(study.GetDocuments());
        Assert.Equal("lf.first", document.Oid); Assert.Equal("Replacement", document.Title);
        Assert.Null(study.GetDocument("FIRST")); Assert.Same(document, study.GetDocument("lf.first"));
        Assert.Equal("Replacement", Assert.Single(study.GetComments()).Description);
        Assert.Equal("Replacement", Assert.Single(study.GetMethods()).Name);
        Assert.Empty(study.GetCodeLists()); Assert.Equal("MedDRA", Assert.Single(study.GetDictionaries()).DictionaryName);
        Assert.Equal("SECOND", Assert.Single(study.GetItemGroups()).Name); Assert.Null(study.GetItemGroup("FIRST"));
    }

    [Fact]
    public void XmlOidNormalizationUsesJavaDefaultCultureBeforeReplacingDefinitions()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
            Assert.Equal("İ", Pinnacle21.Define.Parsers.Xml.BodyParsers.BodyParser.Trim(" i "));
            Assert.Null(Pinnacle21.Define.Parsers.Xml.BodyParsers.BodyParser.Trim(null));
            var study = new XMLParser(XDocument.Parse("""
                <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0"><Study><MetaDataVersion>
                  <def:leaf ID="LF.i"><def:title>Dotted</def:title></def:leaf><def:leaf ID="LF.I"><def:title>Plain</def:title></def:leaf>
                  <MethodDef OID="MT.i" Name="Dotted"/><MethodDef OID="MT.I" Name="Plain"/>
                  <CodeList OID="CL.i" Name="Dotted"/><CodeList OID="CL.I" Name="Plain"/>
                  <ItemGroupDef OID="IG.i" Name="DOTTED"/><ItemGroupDef OID="IG.I" Name="PLAIN"/>
                </MetaDataVersion></Study></ODM>
                """)).Parse(false);
            Assert.Equal(new[] { "Dotted", "Plain" }, study.GetDocuments().Select(document => document.Title));
            Assert.Equal(new[] { "Dotted", "Plain" }, study.GetMethods().Select(method => method.Name));
            Assert.Equal(new[] { "Dotted", "Plain" }, study.GetCodeLists().Select(list => list.Name));
            Assert.Equal(new[] { "DOTTED", "PLAIN" }, study.GetItemGroups().Select(group => group.Name));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void ValidationRetainsMissingAndEmptyValueListOidsAfterReferencedListsAreProcessed()
    {
        var document = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0"><Study><MetaDataVersion>
              <ItemGroupDef OID="IG.LB" Name="LB"><ItemRef ItemOID="IT.RESULT"/></ItemGroupDef>
              <ItemDef OID="IT.RESULT" Name="RESULT"><def:ValueListRef ValueListOID="VL.RESULT"/></ItemDef>
              <def:ValueListDef/><def:ValueListDef OID="VL.RESULT"/>
            </MetaDataVersion></Study></ODM>
            """);
        Assert.Single(new XMLParser(new XDocument(document)).Parse(false).GetValueLists());
        var study = new XMLParser(document, true).Parse(false);
        Assert.Equal(new[] { "LB.RESULT", "" }, study.GetValueLists().Select(list => list.Oid));
        Assert.NotNull(study.GetValueList("", ""));
        var trailing = new XMLParser(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0"><Study><MetaDataVersion><def:ValueListDef OID="VL.LB.RESULT."/></MetaDataVersion></Study></ODM>
            """), true).Parse(false);
        Assert.Equal("LB.RESULT.", trailing.GetValueList("LB", "RESULT")!.Oid);
    }

    [Fact]
    public void WhereClauseDefinitionsReplaceNormalizedDuplicatesAndResolveMissingReferenceOids()
    {
        var study = new XMLParser(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0" xmlns:arm="http://www.cdisc.org/ns/arm/v1.0"><Study><MetaDataVersion>
              <ItemGroupDef OID="IG.LB" Name="LB"><ItemRef ItemOID="IT.TEST"/><ItemRef ItemOID="IT.RESULT"/></ItemGroupDef>
              <ItemDef OID="IT.TEST" Name="TEST"/><ItemDef OID="IT.RESULT" Name="RESULT"><def:ValueListRef ValueListOID="VL.RESULT"/></ItemDef><ItemDef OID="IT.VALUE" Name="VALUE"/>
              <def:WhereClauseDef OID="WC.FIRST"><RangeCheck Comparator="EQ" def:ItemOID="IT.TEST"><CheckValue>OLD</CheckValue></RangeCheck></def:WhereClauseDef>
              <def:WhereClauseDef OID="wc.first"><RangeCheck Comparator="EQ" def:ItemOID="IT.TEST"><CheckValue>NEW</CheckValue></RangeCheck></def:WhereClauseDef>
              <def:WhereClauseDef><RangeCheck Comparator="EQ" def:ItemOID="IT.TEST"><CheckValue>UNNAMED</CheckValue></RangeCheck></def:WhereClauseDef>
              <def:ValueListDef OID="VL.RESULT"><ItemRef ItemOID="IT.VALUE"><def:WhereClauseRef/></ItemRef></def:ValueListDef>
              <arm:AnalysisResultDisplays><arm:ResultDisplay Name="Display"><arm:AnalysisResult><arm:AnalysisDatasets><arm:AnalysisDataset ItemGroupOID="IG.LB"><def:WhereClauseRef/></arm:AnalysisDataset></arm:AnalysisDatasets></arm:AnalysisResult></arm:ResultDisplay></arm:AnalysisResultDisplays>
            </MetaDataVersion></Study></ODM>
            """)).Parse();
        Assert.False(study.HasWhereClause("LB.TEST.EQ.OLD")); Assert.True(study.HasWhereClause("LB.TEST.EQ.NEW"));
        var value = Assert.Single(Assert.Single(study.GetValueLists()).GetItems());
        Assert.Equal("LB.TEST.EQ.UNNAMED", value.WhereClauseOid);
        var dataset = Assert.Single(Assert.Single(study.GetAnalysisResults()).AnalysisDatasets!.GetDatasets());
        Assert.Same(study.GetWhereClause(value.WhereClauseOid), dataset.WhereClause);
        Assert.Same(dataset.WhereClause, study.GetWhereClause(""));
    }

    [Fact]
    public void Version21StandardsKeepMissingOidDistinctFromEmptyOid()
    {
        var study = new XMLParser(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.1"><Study><MetaDataVersion><def:Standards>
              <def:Standard Name="Missing"/><def:Standard OID="" Name="Empty"/>
            </def:Standards></MetaDataVersion></Study></ODM>
            """)).Parse(false);
        Assert.Equal(2, study.GetStandards().Count);
        Assert.True(study.HasStandard(null)); Assert.Null(study.GetStandard(null)!.Oid); Assert.Equal("Missing", study.GetStandard(null)!.Name);
        Assert.True(study.HasStandard("")); Assert.Equal("", study.GetStandard("")!.Oid); Assert.Equal("Empty", study.GetStandard("")!.Name);
    }

    [Fact]
    public void XmlParserKeepsUnnamedDatasetsRulesAndArmDisplays()
    {
        var study = new XMLParser(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0" xmlns:arm="http://www.cdisc.org/ns/arm/v1.0" xmlns:val="http://www.opencdisc.org/schema/validator"><Study><MetaDataVersion>
              <ItemGroupDef OID="IG.UNNAMED"/><val:ValidationRules><val:Range/></val:ValidationRules>
              <arm:AnalysisResultDisplays><arm:ResultDisplay OID="RD.UNNAMED"><arm:AnalysisResult OID="AR.RESULT"/></arm:ResultDisplay></arm:AnalysisResultDisplays>
            </MetaDataVersion></Study></ODM>
            """)).Parse();
        Assert.Equal("UNNAMED", Assert.Single(study.GetItemGroups()).Oid);
        Assert.Same(Assert.Single(study.GetRules()), study.GetRule(null));
        var display = Assert.Single(study.GetResultDisplays()); Assert.Same(display, study.GetResultDisplay(null));
        Assert.Same(Assert.Single(display.GetAnalysisResults()), study.GetAnalysisResult(null, "RESULT"));
    }

    [Fact]
    public void ArmParserRetainsMissingWhereClauseReferencesInStudyLookup()
    {
        var study = new Study();
        var parser = new Pinnacle21.Define.Parsers.Xml.BodyParsers.Arm.ARMParser().SetStudy(study).SetWhereClauseMap(new Dictionary<string, WhereClause>());
        var datasets = parser.ParseAnalysisDatasets(XElement.Parse("""
            <AnalysisDatasets><AnalysisDataset ItemGroupOID="IG.MISSING"><WhereClauseRef WhereClauseOID="WC.MISSING"/><AnalysisVariable ItemOID="IT.MISSING"/></AnalysisDataset></AnalysisDatasets>
            """))!;
        var dataset = Assert.Single(datasets.GetDatasets());
        Assert.Null(dataset.ItemGroup); Assert.Null(dataset.WhereClause); Assert.Null(Assert.Single(dataset.GetAnalysisVariables()).Item);
        Assert.True(study.HasWhereClause("MISSING")); Assert.Null(study.GetWhereClause("MISSING")); Assert.Null(Assert.Single(study.GetWhereClauses()));
        parser.ParseAnalysisDatasets(XElement.Parse("<AnalysisDatasets><AnalysisDataset><WhereClauseRef/></AnalysisDataset></AnalysisDatasets>"));
        Assert.True(study.HasWhereClause("")); Assert.Null(study.GetWhereClause(""));
        Assert.Null(parser.ParseAnalysisResult((IEnumerable<XElement>?)null)); Assert.Null(parser.ParseAnalysisResult(Array.Empty<XElement>()));
    }

    [Fact]
    public void ArmParserRequiresJavaDependenciesOnlyWhenTheMatchingBranchUsesThem()
    {
        var parser = new Pinnacle21.Define.Parsers.Xml.BodyParsers.Arm.ARMParser();
        Assert.Null(parser.ParseProgrammingCode(null)); Assert.Null(parser.ParseDocumentation(null)); Assert.Null(parser.ParseDocumentReference(null)); Assert.Null(parser.ParseAnalysisDatasets(null));
        Assert.Null(parser.ParseAnalysisResult((XElement?)null));
        Assert.Equal("proc means;", parser.ParseProgrammingCode(XElement.Parse("<ProgrammingCode><Code>proc means;</Code></ProgrammingCode>"))!.Code);
        Assert.Throws<NullReferenceException>(() => parser.ParseDocumentReference(XElement.Parse("<DocumentRef leafID='LF.CRF'/>")));
        Assert.Throws<NullReferenceException>(() => parser.ParseAnalysisResult(XElement.Parse("<AnalysisResult/>")));
        Assert.Throws<NullReferenceException>(() => parser.SetStudy(null!));
        var study = new Study(); parser.SetStudy(study);
        Assert.Equal("", parser.ParseAnalysisResult(XElement.Parse("<AnalysisResult/>"))!.ParameterOid);
        Assert.Empty(parser.ParseAnalysisDatasets(XElement.Parse("<AnalysisDatasets/>"))!.GetDatasets());
        Assert.Throws<NullReferenceException>(() => parser.ParseAnalysisResult(XElement.Parse("<AnalysisResult ParameterOID='IT.AD.PARAMCD'/>")));
        var where = new WhereClause(); study.SetWhereClause("EXISTS", where);
        var existing = parser.ParseAnalysisDatasets(XElement.Parse("<AnalysisDatasets><AnalysisDataset><WhereClauseRef WhereClauseOID='WC.EXISTS'/></AnalysisDataset></AnalysisDatasets>"))!;
        Assert.Same(where, Assert.Single(existing.GetDatasets()).WhereClause);
        const string missing = "<AnalysisDatasets><AnalysisDataset><WhereClauseRef WhereClauseOID='WC.MISSING'/></AnalysisDataset></AnalysisDatasets>";
        Assert.Throws<NullReferenceException>(() => parser.ParseAnalysisDatasets(XElement.Parse(missing)));
        Assert.False(study.HasWhereClause("MISSING"));
        parser.SetWhereClauseMap(new Dictionary<string, WhereClause>());
        Assert.Null(Assert.Single(parser.ParseAnalysisDatasets(XElement.Parse(missing))!.GetDatasets()).WhereClause);
        Assert.True(study.HasWhereClause("MISSING"));
        parser.SetWhereClauseMap((IReadOnlyDictionary<string, WhereClause>)null!);
        Assert.Throws<NullReferenceException>(() => parser.ParseAnalysisDatasets(XElement.Parse(missing)));
        parser.SetXPathEvaluator(XPathEvaluator.NewInstance(XDocument.Parse("<ODM/>"), DefineMetadata.V2));
        Assert.Null(parser.ParseAnalysisResult(XElement.Parse("<AnalysisResult ParameterOID='IT.AD.PARAMCD'/>"))!.ParamcdDataset);
        parser.SetXPathEvaluator(null!);
        Assert.Throws<NullReferenceException>(() => parser.ParseAnalysisResult(XElement.Parse("<AnalysisResult ParameterOID='IT.AD.PARAMCD'/>")));
    }

    [Fact]
    public void ArmCollectionsAreReadOnlyLiveViewsWhileDocumentationReferencesAreMutable()
    {
        var dataset = new Pinnacle21.Define.Models.Arm.AnalysisDataset();
        var variables = dataset.GetAnalysisVariables(); var variable = new Pinnacle21.Define.Models.Arm.AnalysisVariable(); dataset.Add(variable);
        Assert.Same(variable, Assert.Single(variables)); Assert.Throws<NotSupportedException>(() => ((ICollection<Pinnacle21.Define.Models.Arm.AnalysisVariable>)variables).Clear());
        var datasets = new Pinnacle21.Define.Models.Arm.AnalysisDatasets(); var view = datasets.GetDatasets(); datasets.Add(dataset);
        Assert.Same(dataset, Assert.Single(view)); Assert.Throws<NotSupportedException>(() => ((ICollection<Pinnacle21.Define.Models.Arm.AnalysisDataset>)view).Clear());
        var display = new Pinnacle21.Define.Models.Arm.ResultDisplay(); var results = display.GetAnalysisResults(); var result = new Pinnacle21.Define.Models.Arm.AnalysisResult(); display.Add(result);
        Assert.Same(result, Assert.Single(results)); Assert.Throws<NotSupportedException>(() => ((ICollection<Pinnacle21.Define.Models.Arm.AnalysisResult>)results).Clear());
        var documentation = new Pinnacle21.Define.Models.Arm.Documentation(); var references = documentation.GetDocumentReferences(); var reference = new DocumentReference(); documentation.AddDocumentReference(reference);
        Assert.Same(reference, Assert.Single(references)); references.Clear(); Assert.Empty(documentation.GetDocumentReferences());
    }

    [Fact]
    public void ItemGroupsRetainUnnamedItemsAndRuleReferencesInInsertionOrder()
    {
        var group = new ItemGroup();
        var unnamed = new Item { Oid = "UNNAMED", Order = "2" };
        var named = new Item { Name = "A", Oid = "A", Order = "1" };
        var replacement = new Item { Oid = "REPLACEMENT", Order = "3" };
        group.AddAll([unnamed, named, replacement]);
        Assert.Equal(new[] { replacement, named }, group.GetItems());
        Assert.Same(replacement, group.GetItem(null));
        Assert.Same(unnamed, group.GetItemByOid("UNNAMED"));
        Assert.Null(group.GetItemByOid(null));
        group.SortItemsByOrder();
        Assert.Equal(new[] { named, replacement }, group.GetItems());
        var unnamedRule = new RuleRef(null, false); var namedRule = new RuleRef("RULE", true); var replacementRule = new RuleRef(null, true);
        group.AddRuleRef(unnamedRule); group.AddRuleRef(namedRule); group.AddRuleRef(replacementRule);
        Assert.Equal(new[] { replacementRule, namedRule }, group.GetRuleRefs());
        Assert.Equal("QNAM", new ItemGroup().SetKeys("QNAM.").JoinedKeyVariables);
        Assert.Equal("USUBJID,QNAM", new ItemGroup().SetKeys("USUBJID,QNAM.").JoinedKeyVariables);
        Assert.Equal("QNAM.,USUBJID", new ItemGroup().SetKeys("QNAM.,USUBJID").JoinedKeyVariables);
        named.Name = null;
        group.SortItemsByOrder();
        Assert.Same(replacement, Assert.Single(group.GetItems()));
    }

    [Fact]
    public void RoleCodelistReferencesAreCollectedEvenWhenItemDefinitionsAreMissing()
    {
        var study = new XMLParser(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0"><Study><MetaDataVersion>
              <ItemGroupDef OID="IG.DM" Name="DM"><ItemRef ItemOID="IT.MISSING" RoleCodeListOID="CL.ROLES"/><ItemRef ItemOID=" " RoleCodeListOID="CL.IGNORED"/></ItemGroupDef>
            </MetaDataVersion></Study></ODM>
            """)).Parse();
        Assert.Empty(study.GetItems()); Assert.Equal("ROLES", Assert.Single(study.RoleCodelistOids));
    }

    [Fact]
    public void XmlKeysAcceptUnicodeSequenceNumbersAndRejectOverflowInsteadOfDiscardingKeys()
    {
        var document = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0"><Study><MetaDataVersion>
              <ItemGroupDef OID="IG.DM" Name="DM"><ItemRef ItemOID="IT.DM.A" KeySequence="٢"/><ItemRef ItemOID="IT.DM.B" KeySequence="１"/></ItemGroupDef>
              <ItemDef OID="IT.DM.A" Name="A"/><ItemDef OID="IT.DM.B" Name="B"/>
            </MetaDataVersion></Study></ODM>
            """);
        var group = Assert.Single(new XMLParser(document).Parse().GetItemGroups());
        Assert.Equal("B,A", group.JoinedKeyVariables);
        Assert.Equal(2, group.GetItem("A")!.KeySequence);
        Assert.Equal(1, group.GetItem("B")!.KeySequence);
        document.Descendants().First(element => element.Name.LocalName == "ItemRef").SetAttributeValue("KeySequence", "2147483648");
        Assert.Throws<FormatException>(() => new XMLParser(document).Parse());
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "''")]
    [InlineData("plain", "'plain'")]
    [InlineData("'", "\"'\"")]
    [InlineData("a\"b\"", "'a\"b\"'")]
    [InlineData("\"a\"b", "'\"a\"b'")]
    [InlineData("\"", "'\"'")]
    [InlineData("a\"\"b", "'a\"\"b'")]
    [InlineData("\"\"", "'\"\"'")]
    [InlineData("a\"\"", "'a\"\"'")]
    [InlineData("\"\"a", "'\"\"a'")]
    [InlineData("a'\"b", "concat(\"a'\", '\"', \"b\")")]
    [InlineData("\"a'b", "concat('\"', \"a'b\")")]
    [InlineData("a'\"\"b", "concat(\"a'\", '\"', '\"', \"b\")")]
    [InlineData("\"\"a'", "concat('\"', '\"', \"a'\")")]
    [InlineData("a'\"", "concat(\"a'\", '\"')")]
    [InlineData("a'\"\"", "concat(\"a'\", '\"')")]
    public void XPathLiteralMatchesJavaStringSplitQuoteSemantics(string? value, string expected)
    {
        Assert.Equal(expected, Pinnacle21.Define.Parsers.Xml.Util.ParserUtils.XPathLiteral(value));
    }

    [Fact]
    public void XPathLiteralsEvaluateQuotedValuesAndPreserveJavaTrailingSplitBehavior()
    {
        var xpath = XPathEvaluator.NewInstance(XDocument.Parse("<ODM/>"), DefineMetadata.V2);
        foreach (var value in new[] { "", "plain", "'", "\"", "\"\"", "a\"\"", "a'\"b", "\"a'b", "a'\"\"b", "\"\"a'", "a'\"" })
            Assert.Equal(value, xpath.Evaluate(Pinnacle21.Define.Parsers.Xml.Util.ParserUtils.XPathLiteral(value)));
        // Java split discards every trailing empty part, then appends only one final double quote.
        Assert.Equal("a'\"", xpath.Evaluate(Pinnacle21.Define.Parsers.Xml.Util.ParserUtils.XPathLiteral("a'\"\"")));
    }

    [Fact]
    public void ArmAnalysisResultToStringUsesJavaFieldLayoutAndNullText()
    {
        var result = new Pinnacle21.Define.Models.Arm.AnalysisResult();
        Assert.Equal("AnalysisResult{oid='null', parameterOid='null', paramcdDataset='null', analysisReason='null', analysisPurpose='null', description=null, analysisDatasets=null, documentation=null, code=null}", result.ToString());
        Assert.Same(result, result.SetOid("AR.ALT").SetParameterOid("AD.PARAMCD").SetParamcdDataset("AD").SetAnalysisReason("Pre-specified").SetAnalysisPurpose(""));
        Assert.Equal("AnalysisResult{oid='AR.ALT', parameterOid='AD.PARAMCD', paramcdDataset='AD', analysisReason='Pre-specified', analysisPurpose='', description=null, analysisDatasets=null, documentation=null, code=null}", result.ToString());
        var description = new Description();
        var datasets = new Pinnacle21.Define.Models.Arm.AnalysisDatasets();
        var documentation = new Pinnacle21.Define.Models.Arm.Documentation();
        var code = new Pinnacle21.Define.Models.Arm.ProgrammingCode();
        Assert.Same(result, result.SetDescription(description).SetAnalysisDatasets(datasets).SetDocumentation(documentation).SetProgrammingCode(code));
        Assert.Same(description, result.Description); Assert.Same(datasets, result.AnalysisDatasets); Assert.Same(documentation, result.Documentation); Assert.Same(code, result.ProgrammingCode);
        Assert.Equal($"AnalysisResult{{oid='AR.ALT', parameterOid='AD.PARAMCD', paramcdDataset='AD', analysisReason='Pre-specified', analysisPurpose='', description={description}, analysisDatasets={datasets}, documentation={documentation}, code={code}}}", result.ToString());
    }

    [Fact]
    public void XPathDocumentAccessorsKeepSharedIdentityAndCurrentRoot()
    {
        var document = XDocument.Parse("<Root><Item/></Root>");
        var xpath = XPathEvaluator.NewInstance(document);
        Assert.Same(document, xpath.Document); Assert.Same(document, xpath.GetDocument());
        Assert.Same(document.Root, xpath.RootElement); Assert.Same(document.Root, xpath.GetRootElement());
        var replacement = new XElement("Replacement");
        document.Root!.ReplaceWith(replacement);
        Assert.Same(replacement, xpath.GetRootElement());
        replacement.Remove();
        Assert.Null(xpath.RootElement); Assert.Null(xpath.GetRootElement());
        Assert.Same(document, xpath.GetDocument());
    }

    [Fact]
    public void XPathPrefixSetterIsFluentAndDoesNotRewritePublicExpressions()
    {
        var document = XDocument.Parse("<Root xmlns:p='urn:test'><p:Item/><Item/></Root>");
        var xpath = XPathEvaluator.NewInstance(document, new Dictionary<string, string> { ["p"] = "urn:test" });
        foreach (var prefix in new[] { "p", "p:", "", "unknown", "unknown:" })
        {
            Assert.Same(xpath, xpath.SetPrefix(prefix));
            Assert.Same(document.Root!.Element("Item"), xpath.SelectSingleElement("/Root/Item"));
            Assert.Same(document.Root.Element(XName.Get("Item", "urn:test")), xpath.SelectSingleElement("/Root/p:Item"));
        }
        Assert.Throws<NullReferenceException>(() => xpath.SetPrefix(null!));
        Assert.Same(document.Root!.Element("Item"), xpath.SelectSingleElement("/Root/Item"));
    }

    [Fact]
    public void XPathCacheKeysLeaveNullVariableReplacementsUnchanged()
    {
        var document = XDocument.Parse("<Root><Item ID='$id'/><Item ID=''/></Root>");
        var xpath = XPathEvaluator.NewInstance(document);
        var variables = new Dictionary<string, string> { ["id"] = null! };
        var literal = document.Root!.Elements().First();
        var empty = document.Root.Elements().Last();
        const string expression = "/Root/Item[@ID='$id']";
        Assert.Same(literal, Assert.Single(xpath.SelectNodes(expression, variables)));
        Assert.Same(literal, xpath.SelectSingleNode(expression, variables));
        Assert.Same(empty, Assert.Single(xpath.SelectNodes("/Root/Item[@ID='']")));
        Assert.Same(empty, xpath.SelectSingleNode("/Root/Item[@ID='']"));
        Assert.Same(literal, xpath.SelectSingleNode(expression));
        Assert.Same(literal, Assert.Single(xpath.SelectNodes(expression)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void XPathCacheKeysRemoveEmptyVariableValuesAndKeepJavaLiteralCollisions(bool single)
    {
        var document = XDocument.Parse("<Root><Item ID='$id'/><Item ID=''/></Root>");
        var xpath = XPathEvaluator.NewInstance(document);
        var variables = new Dictionary<string, string> { ["id"] = "" };
        var literal = document.Root!.Elements().First();
        var empty = document.Root.Elements().Last();
        const string expression = "/Root/Item[@ID='$id']";
        if (single)
        {
            Assert.Same(literal, xpath.SelectSingleNode(expression, variables));
            Assert.Same(literal, xpath.SelectSingleNode("/Root/Item[@ID='']"));
            Assert.Same(empty, xpath.SelectSingleNode(document.Root, "Item[@ID='']"));
            Assert.Same(literal, xpath.SelectSingleNode(expression));
        }
        else
        {
            var cached = xpath.SelectNodes(expression, variables);
            Assert.Same(literal, Assert.Single(cached));
            Assert.Same(cached, xpath.SelectNodes("/Root/Item[@ID='']"));
            Assert.Same(empty, Assert.Single(xpath.SelectNodes(document.Root, "Item[@ID='']")));
            Assert.Same(literal, Assert.Single(xpath.SelectNodes(expression)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void XPathQueriesDoNotResolveUnsetVariablesWhenReturningCachedResults(bool single)
    {
        var document = XDocument.Parse("<Root><Item ID='$id'/></Root>");
        var xpath = XPathEvaluator.NewInstance(document);
        var variables = new Dictionary<string, string> { ["id"] = "$id" };
        const string expression = "/Root/Item[@ID=$id]";
        if (single)
        {
            var cached = xpath.SelectSingleNode(expression, variables);
            Assert.Same(document.Root!.Element("Item"), cached);
            Assert.Same(cached, xpath.SelectSingleNode(expression));
        }
        else
        {
            var cached = xpath.SelectNodes(expression, variables);
            Assert.Same(document.Root!.Element("Item"), Assert.Single(cached));
            Assert.Same(cached, xpath.SelectNodes(expression));
        }
        Assert.Throws<System.Xml.XPath.XPathException>(() => xpath.SelectNodes(document.Root, "Item[@ID=$id]"));
    }

    [Fact]
    public void XPathQueriesResolveVariablesOnlyWhenThePredicateIsEvaluated()
    {
        var document = XDocument.Parse("<Root><Item ID='A'/></Root>");
        var xpath = XPathEvaluator.NewInstance(document);
        const string expression = "/Root/Missing[@ID=$unset]";
        Assert.Empty(xpath.SelectNodes(expression));
        Assert.Null(xpath.SelectSingleNode(expression));
        Assert.Same(document.Root!.Element("Item"), xpath.SelectSingleNode("/Root/Item[true() or @ID=$unset]"));
        document.Root.Add(new XElement("Missing", new XAttribute("ID", "A")));
        Assert.Empty(xpath.SelectNodes(expression));
        var error = Assert.Throws<System.Xml.XPath.XPathException>(() => xpath.SelectSingleNode(expression));
        Assert.Contains($"xpath expression {expression} expects unset variable unset", error.Message);
        Assert.Throws<System.Xml.XPath.XPathException>(() => xpath.SelectNodes(document.Root, "Missing[@ID=$unset]"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void XPathQueriesValidateSyntaxBeforeReturningCachedNodes(bool single)
    {
        var xpath = XPathEvaluator.NewInstance(XDocument.Parse("<Root><Item ID='$value'/></Root>"));
        var variables = new Dictionary<string, string> { ["value"] = "'" };
        const string valid = "/Root/Item[@ID='$value']";
        const string invalid = "/Root/Item[@ID=''']";
        if (single)
        {
            Assert.NotNull(xpath.SelectSingleNode(valid, variables));
            Assert.Throws<System.Xml.XPath.XPathException>(() => xpath.SelectSingleNode(invalid));
        }
        else
        {
            Assert.Single(xpath.SelectNodes(valid, variables));
            Assert.Throws<System.Xml.XPath.XPathException>(() => xpath.SelectNodes(invalid));
        }
    }

    [Fact]
    public void XPathQueriesValidateSyntaxBeforeReturningNullContextResults()
    {
        var xpath = XPathEvaluator.NewInstance(XDocument.Parse("<Root/>"));
        Assert.Throws<System.Xml.XPath.XPathException>(() => xpath.SelectNodes((XObject?)null, "("));
        Assert.Throws<System.Xml.XPath.XPathException>(() => xpath.SelectSingleNode((XObject?)null, "("));
        Assert.Throws<System.Xml.XPath.XPathException>(() => xpath.SelectElements((XObject?)null, "("));
        Assert.Throws<System.Xml.XPath.XPathException>(() => xpath.SelectSingleElement((XObject?)null, "("));
        Assert.Throws<System.Xml.XPath.XPathException>(() => xpath.HasNodes((XObject?)null, "("));
        Assert.Empty(xpath.SelectNodes((XObject?)null, "."));
        Assert.Null(xpath.SelectSingleNode((XObject?)null, "."));
    }

    [Fact]
    public void XPathQueriesKeepCachedListsMutableButElementResultsIndependent()
    {
        var document = XDocument.Parse("<Root><Item/><Item/></Root>");
        var xpath = XPathEvaluator.NewInstance(document);
        const string expression = "/Root/Item";
        var nodes = xpath.SelectNodes(expression);
        var elements = xpath.SelectElements(expression);
        elements.Clear();
        Assert.Equal(2, nodes.Count); Assert.Equal(2, xpath.SelectElements(expression).Count);
        nodes.RemoveAt(0);
        Assert.Same(nodes, xpath.SelectNodes(expression));
        Assert.Single(xpath.SelectElements(expression));
        nodes.Clear();
        Assert.False(xpath.HasNodes(expression)); Assert.Empty(xpath.SelectElements(expression));
        Assert.Equal(2, document.Root!.Elements().Count());
        Assert.Same(document.Root.Elements().First(), xpath.SelectSingleNode(expression));
        Assert.Equal(2, xpath.SelectNodes(document.Root, "Item").Count);
    }

    [Fact]
    public void XPathQueriesBindVariablesAndKeepDocumentCachesSeparateFromRelativeContexts()
    {
        var document = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Item OID="A"/><Item OID="B"/></ODM>
            """);
        var xpath = XPathEvaluator.NewInstance(document, DefineMetadata.V2);
        var first = xpath.SelectSingleElement("/odm:ODM/odm:Item[@OID=$oid]", new Dictionary<string, string> { ["oid"] = "A" });
        var second = xpath.SelectSingleElement("/odm:ODM/odm:Item[@OID=$oid]", new Dictionary<string, string> { ["oid"] = "B" });
        Assert.Equal("A", first!.Attribute("OID")!.Value);
        Assert.Equal("B", second!.Attribute("OID")!.Value);
        Assert.Same(first, xpath.SelectSingleNode("/odm:ODM/odm:Item[@OID=$oid]", new Dictionary<string, string> { ["oid"] = "A" }));
        var cached = xpath.SelectNodes("/odm:ODM/odm:Item");
        Assert.Same(cached, xpath.SelectNodes(document, "/odm:ODM/odm:Item"));
        Assert.Equal(2d, xpath.Evaluate("count(/odm:ODM/odm:Item)"));
        Assert.Equal("A", xpath.SelectSingleNode(first, "@OID") is XAttribute attribute ? attribute.Value : null);
        Assert.Same(first, xpath.SelectSingleElement(first.Attribute("OID")!, ".."));
        Assert.Same(second, xpath.SelectSingleElement(second, "."));
        Assert.Null(xpath.SelectSingleElement(first, "@OID"));
        Assert.Throws<System.Xml.XPath.XPathException>(() => xpath.SelectNodes("/odm:ODM/odm:Item[@OID=$unset]"));
        Assert.Empty(xpath.SelectNodes((XObject?)null, "."));
        Assert.False(xpath.HasNodes("/odm:ODM/odm:Unknown"));
        Assert.Null(xpath.SelectSingleNode("/odm:ODM/odm:Missing"));
        document.Root!.Add(new XElement(document.Root.Name.Namespace + "Unknown"));
        document.Root.Add(new XElement(document.Root.Name.Namespace + "Missing"));
        Assert.True(xpath.HasNodes("/odm:ODM/odm:Unknown" + "[1]"));
        Assert.False(xpath.HasNodes("/odm:ODM/odm:Unknown"));
        var missing = xpath.SelectSingleNode("/odm:ODM/odm:Missing");
        Assert.NotNull(missing);
        Assert.Same(missing, xpath.SelectSingleNode("/odm:ODM/odm:Missing[1]"));
        document.Root.Element(document.Root.Name.Namespace + "Missing")!.Remove();
        Assert.Same(missing, xpath.SelectSingleNode("/odm:ODM/odm:Missing"));
        Assert.Null(xpath.SelectSingleNode("/odm:ODM/odm:Missing[2]"));
        var relative = new XElement(document.Root.Name.Namespace + "Relative");
        document.Root.Add(relative);
        Assert.Same(relative, xpath.SelectSingleNode(document.Root, "odm:Relative"));
        relative.Remove();
        Assert.Null(xpath.SelectSingleNode(document.Root, "odm:Relative"));
    }

    [Fact]
    public void PreservesVersionComponentAndSuffixComparisonSemantics()
    {
        Assert.True(DefineVersion.Comparer.Compare(new DefineVersion(2), new DefineVersion(2, 0)) > 0);
        Assert.True(DefineVersion.Comparer.Compare(new DefineVersion(2, 1, "rc"), new DefineVersion(2, 1)) < 0);
        Assert.Equal(0, DefineVersion.CaseInsensitiveComparer.Compare(new DefineVersion(2, 1, "RC"), new DefineVersion(2, 1, "rc")));
        Assert.NotEqual(new DefineVersion(2, 1, "RC"), new DefineVersion(2, 1, "rc"));
        Assert.Equal("2.0.0.0-rc", new DefineVersion(2, "rc").AsRevision(true).ToString());
        Assert.Equal("2.0.0", new DefineVersion(2, "rc").AsBuild(false).ToString());
        Assert.Null(DefineVersion.Parse("2..1"));
        Assert.Null(DefineVersion.Parse("2.1.0.0.1"));
        Assert.Null(DefineVersion.Parse("2147483648"));
        Assert.Throws<ArgumentException>(() => DefineVersion.Parse("2.1", 5));
        Assert.Throws<ArgumentException>(() => new DefineVersion(-1));
        Assert.True(DefineMetadata.V2_1.CompareTo(DefineMetadata.V2) > 0);
        Assert.Throws<ArgumentNullException>(() => DefineMetadata.Compare("invalid", DefineMetadata.V2));
    }

    [Theory]
    [InlineData("RC", "rc", 0)]
    [InlineData("\u0130", "i", 0)]
    [InlineData("\u0131", "I", 0)]
    [InlineData("\u017F", "S", 0)]
    [InlineData("\u212A", "k", 0)]
    [InlineData("\u0131", "j", -1)]
    [InlineData("A", "c", -2)]
    [InlineData("a", "aa", -1)]
    [InlineData("\uD801\uDC00", "\uD801\uDC28", -40)]
    public void VersionSuffixComparisonsUseJavaEightUtf16CharacterFolding(string left, string right, int expected)
    {
        Assert.Equal(expected, DefineVersion.CaseInsensitiveComparer.Compare(new DefineVersion(2, 1, left), new DefineVersion(2, 1, right)));
        Assert.Equal(-expected, DefineVersion.CaseInsensitiveComparer.Compare(new DefineVersion(2, 1, right), new DefineVersion(2, 1, left)));
    }

    [Fact]
    public void VersionsAcceptJavaUnicodeDigitsAndRejectInvalidComponents()
    {
        Assert.Equal(new DefineVersion(2, 1, 0, "rc"), DefineVersion.Parse("+٢.１.०-rc"));
        Assert.Equal(new DefineVersion(2, 1, 0), DefineVersion.Parse("٢.１", 3));
        Assert.Null(DefineVersion.Parse("٢١٤٧٤٨٣٦٤٨"));
        Assert.Null(DefineVersion.Parse("٢.Ⅲ"));
        Assert.Null(DefineVersion.Parse("٢. １"));
        Assert.Throws<IndexOutOfRangeException>(() => DefineVersion.Parse(""));
        Assert.Equal(new DefineVersion(0, 0), DefineVersion.Parse("-", 2));
    }

    [Theory]
    [InlineData("CRF 0x10 010 09 2L 3f 4D 1e2 5. .5", "0x10 010 2L 3f 4D 1e2 5. .5")]
    [InlineData("CRF 10 10", "1010")]
    [InlineData("CRF 10\u200312 11", "11")]
    [InlineData("CRF NaN Infinity 1e 1e+ 0x 1.2L", "")]
    [InlineData("CRF 08 09 0xG 00 077 0XAF -0xF +0xF", "00 077 0XAF -0xF +0xF")]
    [InlineData("CRF 1e-2 +2 -3 1F 1d 1l 0.", "1e-2 +2 -3 1F 1d 1l 0.")]
    public void LegacyOriginsKeepJavaCreatableNumberAndSeparatorSemantics(string origin, string expected)
    {
        var document = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.2" xmlns:def="http://www.cdisc.org/ns/def/v1.0"><Study><MetaDataVersion>
              <ItemGroupDef OID="IG.LB" Name="LB"><ItemRef ItemOID="IT.LB.RESULT"/></ItemGroupDef>
              <ItemDef OID="IT.LB.RESULT" Name="RESULT"/>
            </MetaDataVersion></Study></ODM>
            """);
        document.Descendants().Single(element => element.Name.LocalName == "ItemDef").SetAttributeValue("Origin", origin);
        Assert.Equal(expected, new XMLParser(document).Parse().GetItem("LB", "RESULT")!.Pages);
    }

    [Fact]
    public void IgnoresStandardsOutsideMetadataAndRejectsDtdDeclarations()
    {
        var document = System.Xml.Linq.XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.1">
              <def:Standards><def:Standard OID="WRONG" Type="IG"/></def:Standards>
              <Study><MetaDataVersion><def:Standards><def:Standard OID="STD.CT" Type="CT"/></def:Standards></MetaDataVersion></Study>
            </ODM>
            """);
        var standard = Assert.Single(MetadataExtractor.GetStandards(DefineMetadata.V2_1, document));
        Assert.Equal("STD.CT", standard.Oid);
        Assert.True(standard.IsControlledTerminology);
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "<!DOCTYPE ODM [<!ENTITY value 'external'>]><ODM>&value;</ODM>");
            var exception = Assert.Throws<IOException>(() => MetadataExtractor.GetStandards(path, DefineMetadata.V2_1));
            Assert.IsType<System.Xml.XmlException>(exception.InnerException);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void MetadataExtractionFindsFirstMatchingStandardsAcrossStudiesAndVersions()
    {
        var document = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.1">
              <Study><MetaDataVersion/></Study>
              <Study><MetaDataVersion/><MetaDataVersion><def:Standards><def:Standard OID="STD.MATCH"/></def:Standards></MetaDataVersion></Study>
              <Study><MetaDataVersion><def:Standards><def:Standard OID="STD.LATER"/></def:Standards></MetaDataVersion></Study>
            </ODM>
            """);
        Assert.Equal("STD.MATCH", Assert.Single(MetadataExtractor.GetStandards(DefineMetadata.V2_1, document)).Oid);
        document.Root!.Name = document.Root.Name.Namespace + "NotODM";
        Assert.Empty(MetadataExtractor.GetStandards(DefineMetadata.V2_1, document));
    }

    [Fact]
    public void MetadataExtractionUsesSuppliedXPathNamespacesAndSingleNodeCache()
    {
        var document = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.1" xmlns:alternate="urn:alternate">
              <Study><MetaDataVersion>
                <def:Standards><def:Standard OID="STD.DEFAULT"/></def:Standards>
                <alternate:Standards><alternate:Standard OID="STD.ALTERNATE" def:CommentOID="COM.MATCH"/></alternate:Standards>
              </MetaDataVersion></Study>
            </ODM>
            """);
        var namespaces = DefineMetadata.V2_1.Namespaces.XPathNamespaces().ToDictionary(pair => pair.Key, pair => pair.Value);
        namespaces["def"] = "urn:alternate";
        var xpath = XPathEvaluator.NewInstance(document, namespaces);
        var standard = Assert.Single(MetadataExtractor.GetStandards(DefineMetadata.V2_1, xpath));
        Assert.Equal("STD.ALTERNATE", standard.Oid); Assert.Equal("COM.MATCH", standard.CommentOid);
        var standards = document.Descendants().Single(element => element.Name == XName.Get("Standards", "urn:alternate"));
        standards.Remove();
        Assert.Equal("STD.ALTERNATE", Assert.Single(MetadataExtractor.GetStandards(DefineMetadata.V2_1, xpath)).Oid);
        Assert.Empty(MetadataExtractor.GetStandards(DefineMetadata.V2_1, XPathEvaluator.NewInstance(document, namespaces)));
        Assert.Equal("STD.DEFAULT", Assert.Single(MetadataExtractor.GetStandards(DefineMetadata.V2_1, document)).Oid);
    }

    [Fact]
    public void FallsBackToNamespaceAndExtractsMultipleStandards()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("<ODM xmlns:def=\"http://www.cdisc.org/ns/def/v1.0\"/>"));
        Assert.Equal(DefineMetadata.V1, DefineMetadata.ParseVersion(stream));
        Assert.Equal(DefineMetadata.V2, DefineMetadata.ParseVersion(new MemoryStream(Encoding.UTF8.GetBytes("<ODM/>"))));

        var path = Path.Combine(Path.GetTempPath(), "define-standards-" + Guid.NewGuid().ToString("N") + ".xml");
        File.WriteAllText(path, """
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.1" def:DefineVersion="2.1">
              <Study><MetaDataVersion>
                <def:Standards>
                  <def:Standard OID="STD.1" Name="SDTMIG" Type="IG" PublishingSet="SDTM" Version="3.4" Status="Final" def:CommentOID="COM.1"/>
                </def:Standards>
              </MetaDataVersion></Study>
            </ODM>
            """);
        try
        {
            Assert.Equal(DefineMetadata.V2_1, MetadataExtractor.GetDefineMetadata(path));
            var standard = Assert.Single(MetadataExtractor.GetStandards(path));
            Assert.Equal("STD.1", standard.Oid);
            Assert.Equal("SDTMIG", standard.Name);
            Assert.True(standard.IsImplementationGuide);
            Assert.False(standard.IsControlledTerminology);
            Assert.Equal("3.4", standard.Version);
            Assert.Equal("COM.1", standard.CommentOid);
            Assert.Empty(MetadataExtractor.GetStandards(path, DefineMetadata.V2));
            Assert.True(DefineMetadata.V2_1.Origins.ArePagesRequired(new Item { Origin = "Collected", Source = "Subject" }));
            Assert.False(DefineMetadata.V2.Origins.ArePagesRequired(new Item { Origin = "Collected" }));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("one")]
    [InlineData("two")]
    public void XPathEvaluatorExposesJavaSelectionOverloadsAndVariableSubstitution(string selectedId)
    {
        var document = XDocument.Parse("""
            <ODM xmlns="urn:odm" xmlns:def="urn:def"><Study><MetaDataVersion>
              <ItemDef OID="IT.one" Name="one"/><ItemDef OID="IT.two" Name="two"/>
            </MetaDataVersion></Study></ODM>
            """);
        var evaluator = XPathEvaluator.NewInstance(document, new Dictionary<string, string> { ["odm"] = "urn:odm", ["def"] = "urn:def" });
        Assert.Same(document, evaluator.GetDocument()); Assert.Same(document.Root, evaluator.GetRootElement());
        Assert.Same(evaluator, evaluator.SetPrefix("odm"));
        var variables = new Dictionary<string, string> { ["id"] = "IT." + selectedId };
        var expression = "/*[self::odm:ODM]/odm:Study/odm:MetaDataVersion/odm:ItemDef[@OID=$id]";
        var elements = evaluator.SelectElements(expression, variables);
        Assert.Single(elements); Assert.Equal(selectedId, elements[0].Attribute("Name")!.Value);
        Assert.Same(elements[0], evaluator.SelectSingleElement(expression, variables));
        Assert.Same(elements[0], evaluator.SelectSingleNode(expression, variables));
        Assert.Equal(new XObject[] { elements[0] }, evaluator.SelectNodes(expression, variables));
        Assert.True(evaluator.HasNodes(expression, variables));
        Assert.Empty(evaluator.SelectElements(expression, new Dictionary<string, string> { ["id"] = "IT.missing" }));
    }

    [Fact]
    public void XPathEvaluatorKeepsDocumentCacheKeysIndependentForVariableValuesAndNodeContext()
    {
        var document = XDocument.Parse("""
            <ODM xmlns="urn:odm"><Study><MetaDataVersion>
              <ItemDef OID="IT.one" Name="one"/><ItemDef OID="IT.two" Name="two"/>
            </MetaDataVersion></Study></ODM>
            """);
        var evaluator = XPathEvaluator.NewInstance(document, new Dictionary<string, string> { ["odm"] = "urn:odm" });
        const string expression = "/*[self::odm:ODM]/odm:Study/odm:MetaDataVersion/odm:ItemDef[@OID=$id]";
        var one = evaluator.SelectSingleNode(expression, new Dictionary<string, string> { ["id"] = "IT.one" });
        var two = evaluator.SelectSingleNode(expression, new Dictionary<string, string> { ["id"] = "IT.two" });
        Assert.Equal("one", ((XElement)one!).Attribute("Name")!.Value);
        Assert.Equal("two", ((XElement)two!).Attribute("Name")!.Value);
        var metadata = document.Root!.Descendants().Single(element => element.Name.LocalName == "MetaDataVersion");
        Assert.Empty(evaluator.SelectNodes(metadata, "odm:ItemDef[@OID=$id]", new Dictionary<string, string> { ["id"] = "IT.missing" }));
        Assert.Throws<XPathException>(() => evaluator.SelectNodes(expression));
    }

    [Theory]
    [InlineData("\0")]
    [InlineData("docs\0/acrf.pdf")]
    [InlineData("docs/acrf\0.pdf")]
    public void DocumentTypeDetectionRejectsNullCharactersWithoutChangingPriorState(string href)
    {
        var document = new Document().SetType(DocumentType.Leaf).SetHref("stored.pdf");
        Assert.Throws<ArgumentException>(() => document.SetType(href));
        Assert.Equal(DocumentType.Leaf, document.Type); Assert.Equal("stored.pdf", document.Href);
    }

    [Fact]
    public void DocumentEnumTypeSetterAcceptsNullIndependentlyOfNullHrefDetection()
    {
        var setter = typeof(Document).GetMethod(nameof(Document.SetType), [typeof(DocumentType?)]);
        Assert.NotNull(setter);
        var document = new Document().SetType(DocumentType.AnnotatedCrf);
        Assert.Same(document, setter.Invoke(document, [null])); Assert.Null(document.Type);
        Assert.Same(document, document.SetType((string?)null)); Assert.Equal(DocumentType.Leaf, document.Type);
        Assert.Same(document, document.SetType(DocumentType.Supplemental)); Assert.Equal(DocumentType.Supplemental, document.Type);
    }

    [Fact]
    public void NonStandardAndHasNoDataStringGettersPreserveJavaRawValues()
    {
        var codeList = new CodeList().SetNonStandard(" yes ");
        Assert.Equal(" yes ", codeList.GetIsNonStandardString());
        Assert.False(codeList.IsNonStandard);
        Assert.Same(codeList, codeList.SetNonStandard(true));
        Assert.Equal("Yes", codeList.GetIsNonStandardString());
        Assert.True(codeList.IsNonStandard);

        var item = new Item().SetNonStandard("raw").SetHasNoData("value");
        Assert.Equal("raw", item.GetIsNonStandardString());
        Assert.Equal("value", item.GetHasNoDataString());
        Assert.False(item.IsNonStandard); Assert.False(item.HasNoData);
        Assert.Same(item, item.SetNonStandard(true).SetHasNoData(true));
        Assert.Equal("Yes", item.GetIsNonStandardString()); Assert.Equal("Yes", item.GetHasNoDataString());

        var group = new ItemGroup().SetNonStandard("raw").SetHasNoData("value");
        Assert.Equal("raw", group.GetIsNonStandardString());
        Assert.Equal("value", group.GetHasNoDataString());
        Assert.False(group.IsNonStandard); Assert.False(group.HasNoData);
        Assert.Same(group, group.SetNonStandard(true).SetHasNoData(true));
        Assert.Equal("Yes", group.GetIsNonStandardString()); Assert.Equal("Yes", group.GetHasNoDataString());
    }
    [Fact]
    public void DocumentTypeAndDefine1PagesFollowDefaultLocaleCaseConversion()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Assert.Equal(DocumentType.AnnotatedCrf, new Document().SetType("Icrf.pdf").Type);
            Assert.Equal(DocumentType.AnnotatedCrf, new Document().SetType(@"docs\blankcrf.PDF").Type);
            Assert.Equal(DocumentType.AnnotatedCrf, new Document().SetType("foo.CRF.backup").Type);
            Assert.Equal(DocumentType.Supplemental, new Document().SetType("file.crf").Type);
            Assert.Equal(DocumentType.Supplemental, new Document().SetType(".pdf").Type);
            Assert.Equal(DocumentType.Leaf, new Document().SetType(" ").Type);
            Assert.True(DefineMetadata.V1.Origins.ArePagesRequired(new Item { Origin = "CRF" }));
            Assert.False(DefineMetadata.V1.Origins.ArePagesRequired(new Item { Origin = "cIrf" }));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        try { Assert.Equal(DocumentType.AnnotatedCrf, new Document().SetType("Icrf.pdf").Type); }
        finally { CultureInfo.CurrentCulture = previous; }
    }
}

using System.Collections.ObjectModel;
using Pinnacle21.Define.Validator.Report;
using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Define.Validator.Resources;

public sealed record Rule(string Id, string? Category, string Message, string? Description, DiagnosticType Type, string? PublisherId = null, string? Impact = null)
{
    public static Builder NewBuilder() => new();
    public sealed class Builder
    {
        private string id = "";
        private string message = "";
        private string? description;
        private string? category;
        private DiagnosticType type = DiagnosticType.Error;
        private string? publisherId;
        private string? impact;
        public Builder SetId(string value) { id = value; return this; }
        public Builder SetMessage(string value) { message = value; return this; }
        public Builder SetDescription(string? value) { description = value; return this; }
        public Builder SetCategory(string? value) { category = value; return this; }
        public Builder SetType(DiagnosticType value) { type = value; return this; }
        public Builder SetPublisherId(string? value) { publisherId = value; return this; }
        public Builder SetImpact(string? value) { impact = value; return this; }
        public Rule Build() => new(id, category, message, description, type, publisherId, impact);
    }

    public Diagnostic ToDiagnostic(SourceDetails source, string message, IReadOnlyDictionary<string, string?> values, DiagnosticLocator? locator = null)
    {
        var metadata = new ReadOnlyDictionary<string, string?>(new Dictionary<string, string?> { ["Impact"] = Impact });
        return new DiagnosticImpl(Id, Category, message, Description, Type, source, new DataDetails(0, DataInfo.Variable),
            values, metadata, locator).ToDiagnostic(PublisherId);
    }
}

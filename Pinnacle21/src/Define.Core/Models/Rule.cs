using System.Collections.ObjectModel;

namespace Pinnacle21.Define.Models;

public sealed class Rule
{
    public static readonly IComparer<Rule> RuleIdComparer = Comparer<Rule>.Create((a, b) => a.Id is null ? b.Id is null ? 0 : 1 : b.Id is null ? -1 : string.CompareOrdinal(a.Id, b.Id));
    public Rule(string? name, string? id, string? category, string? message, string? description, string? type,
        string? publisherId, string? impact, bool? isMetadata, bool? ignoringContext)
        : this(name, id, category, message, description, type, publisherId, impact, isMetadata, ignoringContext, new Dictionary<string, string?>()) { }
    public Rule(string? name, string? id, string? category, string? message, string? description, string? type,
        string? publisherId, string? impact, bool? isMetadata, bool? ignoringContext, IReadOnlyDictionary<string, string?> properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        Name = name; Id = id; Category = category; Message = message; Description = description; Type = type;
        PublisherId = publisherId; Impact = impact; IsMetadata = isMetadata; IgnoringContext = ignoringContext;
        Properties = properties is IDictionary<string, string?> mutable ? new ReadOnlyDictionary<string, string?>(mutable) : properties;
    }
    public string? Name { get; }
    public string? Id { get; }
    public string? Category { get; }
    public string? Message { get; }
    public string? Description { get; }
    public string? Type { get; }
    public string? PublisherId { get; }
    public string? Impact { get; }
    public bool? IsMetadata { get; }
    public bool? IgnoringContext { get; }
    public IReadOnlyDictionary<string, string?> Properties { get; }
    public static Builder NewBuilder() => new();
    public sealed class Builder
    {
        private string? name, id, category, message, description, type, publisherId, impact;
        private bool? metadata, ignoreContext;
        private IReadOnlyDictionary<string, string?>? properties;
        public Builder SetName(string? value) { name = value; return this; }
        public Builder SetId(string? value) { id = value; return this; }
        public Builder SetCategory(string? value) { category = value; return this; }
        public Builder SetMessage(string? value) { message = value; return this; }
        public Builder SetDescription(string? value) { description = value; return this; }
        public Builder SetType(string? value) { type = value; return this; }
        public Builder SetPublisherId(string? value) { publisherId = value; return this; }
        public Builder SetImpact(string? value) { impact = value; return this; }
        public Builder SetIsMetadata(bool? value) { metadata = value; return this; }
        public Builder SetIgnoringContext(bool? value) { ignoreContext = value; return this; }
        public Builder SetProperties(IReadOnlyDictionary<string, string?> value) { properties = value; return this; }
        public Rule Build() => new(name, id, category, message, description, type, publisherId, impact, metadata, ignoreContext, properties!);
    }
}

public sealed class RuleRef(string? ruleId, bool? active)
{
    public string? RuleId { get; } = ruleId;
    public bool? IsActive { get; } = active;
}

public sealed class Prototype(string? itemGroupOid, string? datasetName, string? keyVariables)
{
    public string? ItemGroupOid { get; } = itemGroupOid;
    public string? DatasetName { get; } = datasetName;
    public string? KeyVariables { get; } = keyVariables;
}

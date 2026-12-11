using System.Runtime.CompilerServices;

namespace Pinnacle21.Define.Validator.Content;

[AttributeUsage(AttributeTargets.Method)]
public sealed class ValidationRuleAttribute(string id, [CallerLineNumber] int declarationOrder = 0) : Attribute
{
    public string Id { get; } = id;
    // Each rule class is declared in a single file. The compiler records the order in the attribute.
    public int DeclarationOrder { get; } = declarationOrder;
    public bool IsPreCheck { get; set; }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class ForExternalVendorAttribute : Attribute;

[AttributeUsage(AttributeTargets.Method)]
public sealed class SupplementalValidationRuleAttribute(string id) : Attribute
{
    public string Id { get; } = id;
}

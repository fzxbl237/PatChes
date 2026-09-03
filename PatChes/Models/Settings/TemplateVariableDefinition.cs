using System.Collections.Generic;

namespace PatChes.Models.Settings;

public readonly record struct TemplateVariableKey(string DatasetName, string VariableName);

public sealed record TemplateVariableDefinition(string? Label, IReadOnlyList<string> Cores);

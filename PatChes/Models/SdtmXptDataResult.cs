using System.Collections.Generic;

namespace PatChes.Models;

public sealed record SdtmXptDataResult(
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows);

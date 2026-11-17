using System.Collections.Generic;

namespace PatChes.Models;

public sealed record DefineExcelImportResult(
    int DatasetCount,
    int VariableCount,
    int ValueLevelCount,
    int CodeListCount,
    int TermCount,
    int MethodCount,
    int CommentCount,
    int DocumentCount,
    int DictionaryCount,
    IReadOnlyList<string> Warnings);

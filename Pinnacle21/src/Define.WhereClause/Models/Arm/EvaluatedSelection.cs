namespace Pinnacle21.Define.Models.Arm;

public sealed class EvaluatedSelectionCriterion(string? dataset, Models.EvaluatedWhereClause? whereClause)
{
    public string? Dataset { get; } = dataset;
    public Models.EvaluatedWhereClause? WhereClause { get; } = whereClause;
}

public sealed class EvaluatedSelectionCriteria(IReadOnlyList<EvaluatedSelectionCriterion>? selectionCriterionList, bool isValid)
{
    public IReadOnlyList<EvaluatedSelectionCriterion>? SelectionCriterionList { get; } = selectionCriterionList;
    public bool IsValid { get; } = isValid;
}

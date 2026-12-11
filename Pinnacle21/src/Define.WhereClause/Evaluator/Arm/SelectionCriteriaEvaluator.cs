using Pinnacle21.Define.Evaluator;
using Pinnacle21.Define.Models.Arm;
using Pinnacle21.Define.Parser;

namespace Pinnacle21.Define.Evaluator.Arm;

public class SelectionCriteriaEvaluator
{
    public EvaluatedSelectionCriteria Parse(string? selectionCriteriaText)
    {
        try
        {
            var parser = new AnalysisCriteriaParser(AnalysisCriteriaParserOptions.CreateBuilder().SetAllowOperatorSymbols(false).Build());
            var criteria = parser.Parse(selectionCriteriaText)
                .Select(item => new EvaluatedSelectionCriterion(item.Dataset, WhereClauseEvaluator.GetEvaluatedWhereClause(item.Comparisons)))
                .ToList();
            return criteria.Count == 0
                ? new EvaluatedSelectionCriteria([], false)
                : new EvaluatedSelectionCriteria(criteria, true);
        }
        catch (SyntaxException)
        {
            return new EvaluatedSelectionCriteria([], false);
        }
    }
}

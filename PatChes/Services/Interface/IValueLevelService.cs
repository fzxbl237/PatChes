using System.Collections.Generic;
using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Dto;

namespace PatChes.Services.Interface;

public interface IValueLevelService
{
    Task<List<ValueLevelDto>> GetAllValueLevelDtosAsync();
    Task<List<ValueLevelDto>> GetAllValueLevelDtosWithoutErrorAsync();
    Task<List<ValueLevel>> GetAllValueLevelsWithoutErrorAsync();
    Task<int> DeleteValueLevelAsync(ValueLevelDto valueLevelDto);
    async Task<int> DeleteValueLevelsAsync(IReadOnlyList<ValueLevelDto> valueLevels)
    {
        var deleted = 0;
        var seen = new HashSet<int>();
        foreach (var valueLevel in valueLevels)
            if (valueLevel.Id > 0 && seen.Add(valueLevel.Id))
                deleted += await DeleteValueLevelAsync(valueLevel);
        return deleted;
    }
    Task<int> UpdateValueLevelAsync(ValueLevelDto valueLevelDto);
    Task<ValueLevelDto> InsertValueLevelAsync(ValueLevel valueLevel);
    Task<ValueLevelDto> InsertValueLevelAsync(ValueLevelDto valueLevelDto);
    Task<bool> SaveValueLevelsAsync(List<ValueLevelDto> valueLevels);
    Task<int> AssignMethodToValueLevelsAsync(int methodId, string methodUniqueId, IReadOnlyList<int> valueLevelIds);
    Task<int> AssignCommentToValueLevelsAsync(int commentId, string commentUniqueId, IReadOnlyList<int> valueLevelIds);
}

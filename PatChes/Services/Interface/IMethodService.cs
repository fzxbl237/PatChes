using System.Collections.Generic;
using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Dto;
using SqlSugar;

namespace PatChes.Services.Interface;

public interface IMethodService
{
    Task<List<MethodDto>> GetAllMethodDtosAsync();
    Task<List<MethodDto>> GetAllMethodDtosWithoutErrorAsync();
    Task<Dictionary<string, MethodDto>> GetAllMethodDtosWithoutErrorDictionaryAsync();
    Task<List<Method>> GetAllMethodsWithoutErrorAsync();
    Task<bool> MethodExistsAsync(string methodUniqueId);
    Task<Dictionary<string, string>> ConfirmMethodReferenceAsync(MethodDto methodDto);
    Task<HashSet<int>> GetReferencedMethodIdsAsync();
    Task<int> DeleteMethodAsync(MethodDto methodDto, bool clearReferences = true);
    async Task<int> DeleteMethodsAsync(IReadOnlyList<MethodDto> methods, IReadOnlyDictionary<int, bool>? clearReferencesById = null)
    {
        var deleted = 0;
        var seen = new HashSet<int>();
        foreach (var method in methods)
            if (method.Id > 0 && seen.Add(method.Id))
                deleted += await DeleteMethodAsync(
                    method,
                    clearReferencesById == null || !clearReferencesById.TryGetValue(method.Id, out var clear) || clear);
        return deleted;
    }
    Task<int> UpdateMethodAsync(MethodDto methodDto);
    Task<MethodDto> InsertMethodAsync(Method method);
    Task<MethodDto> InsertMethodAsync(MethodDto methodDto, bool linkMatchingVariables, string? variableMatchMode, string? variableMatchText);
    Task<int> SaveMethodsAsync(List<MethodDto> methods);
    Task<int> InitializeTemplateMethodsAsync(IReadOnlyCollection<Variable> importedVariables, ISqlSugarClient? db = null);
}
using System.Collections.Generic;
using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Dto;

namespace PatChes.Services.Interface;

public interface IDictionaryService
{
    Task<List<Dictionary>> GetAllDictionariesAsync();
    Task<List<Dictionary>> GetAllDictionariesWithoutErrorAsync();
    Task<List<DictionaryDto>> GetAllDictionaryDtosAsync();
    Task<List<DictionaryDto>> GetAllDictionaryDtosWithoutErrorAsync();
    Task<Dictionary<string, DictionaryDto>> GetAllDictionaryDtosWithoutErrorDictionaryAsync();
    Task<List<string?>> GetDictionaryVersionsByDictionaryNameAsync(string dictionaryName);
    Task<List<string>> GetAllDictionaryNamesAsync();
    Task<bool> DictionaryExistsAsync(string dictionaryUniqueId);
    Task<Dictionary?> GetDictionaryByIdAsync(int id);
    Task<Dictionary> InsertDictionaryAsync(DictionaryDto dictionary);
    Task<Dictionary> UpdateDictionaryAsync(DictionaryDto dictionary);
    Task<Dictionary<string, string>> ConfirmDictionaryReferenceAsync(DictionaryDto dictionary);
    Task<HashSet<int>> GetReferencedDictionaryIdsAsync();
    Task<int> DeleteDictionaryAsync(DictionaryDto dictionary, bool clearReferences = true);
    async Task<int> DeleteDictionariesAsync(IReadOnlyList<DictionaryDto> dictionaries, IReadOnlyDictionary<int, bool>? clearReferencesById = null)
    {
        var deleted = 0;
        var seen = new HashSet<int>();
        foreach (var dictionary in dictionaries)
            if (dictionary.Id > 0 && seen.Add(dictionary.Id))
                deleted += await DeleteDictionaryAsync(
                    dictionary,
                    clearReferencesById == null || !clearReferencesById.TryGetValue(dictionary.Id, out var clear) || clear);
        return deleted;
    }
    Task<int> SaveDictionariesAsync(List<DictionaryDto> dictionaries);
}

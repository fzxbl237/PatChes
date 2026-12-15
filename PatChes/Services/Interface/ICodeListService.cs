using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Models.Settings;

namespace PatChes.Services.Interface;

public interface ICodeListService
{
    Task<List<CodeListDto>> GetAllCodeListDtosAsync();
    async Task<CodeListDto?> GetCodeListDtoAsync(int id) =>
        (await GetAllCodeListDtosAsync()).FirstOrDefault(codeList => codeList.Id == id);
    Task<List<CodeListDto>> GetAllCodeListDtosWithoutErrorAsync();
    Task<Dictionary<string, CodeListDto>> GetAllCodeListDtosWithoutErrorDictionaryAsync();
    Task<List<CodeList>> GetAllCodeListsWithoutErrorAsync();
    Task<List<CodeList>> GetAllCodeListsAsync();
    Task<Dictionary<string, string>> ConfirmCodeListReferenceAsync(CodeListDto codeListDto);
    Task<HashSet<int>> GetReferencedCodeListIdsAsync();

    Task<bool> DeleteCodeListAsync(CodeListDto codeListDto, bool clearReferences = true);
    async Task<int> DeleteCodeListsAsync(IReadOnlyList<CodeListDto> codeLists, IReadOnlyDictionary<int, bool>? clearReferencesById = null)
    {
        var deleted = 0;
        var seen = new HashSet<int>();
        foreach (var codeList in codeLists)
            if (codeList.Id > 0 && seen.Add(codeList.Id) && await DeleteCodeListAsync(
                    codeList,
                    clearReferencesById == null || !clearReferencesById.TryGetValue(codeList.Id, out var clear) || clear))
                deleted++;
        return deleted;
    }
    
    Task<int> UpdateCodeListAsync(CodeListDto codeListDto, bool updateReferenceIds = false);

    Task<int> UpdateCodeListWithTermsAsync(CodeListDto codeListDto);
    
    Task<CodeListDto> InsertCodeListAsync(CodeList codeList);
    
    Task<CodeListDto> InsertCodeListAsync(CodeListDto codeListDto);

    Task MergeCodeListsAsync(CodeListDto mergedCodeList, List<int> sourceCodeListIds);

    Task<int> SaveCodeListsAsync(List<CodeListDto> codeLists);
    
    // Task<bool> VariableHasCodeListAsync(string? variableName);

    Task<VariableCodeList?> GetCodeListRefByVariableAsync(string? variableName);
    
    Task<CodeListTerm?> GetCodeListTermAsync(string? codeListOid,string? term);

    Task<List<CodeListTerm>> GetCodeListTermsByCodeAsync(string? codeListCode);

    Task<CodeListTerm?> GetCodeListTermByCodeAsync(string? codeListCode, string? codeValue);
    
    Task<List<CodeListTerm>> GetCodeListTermsAsync(string? codeListOid);
    
    Task<CodeListReference?> GetCodeListReferenceByOidAsync(string? codeListOid);

    Task<List<CodeListReference>> GetAllCodeListReferencesAsync();

    Task<List<string>> GetSdtmCtVersionsAsync();

    Task<List<CodeListReference>> GetAllCodeListReferencesAsync(string? sdtmCtVersion);

    Task<CodeListReference?> GetCodeListReferenceByOidAsync(string? codeListOid, string? sdtmCtVersion);

    Task<List<CodeListTerm>> GetCodeListTermsAsync(string? codeListOid, string? sdtmCtVersion);

    Task<List<CodeListTerm>> GetCodeListTermsByCodeAsync(string? codeListCode, string? sdtmCtVersion);

    Task<CodeListTerm?> GetCodeListTermAsync(string? codeListOid, string? term, string? sdtmCtVersion);
}
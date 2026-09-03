using System.Collections.Generic;
using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Settings;

namespace PatChes.Services.Interface;

public interface ITermService
{
    Task<List<TermDto>> GetAllTermDtosAsync();
    Task<List<TermDto>> GetAllTermDtosWithoutErrorAsync();
    Task<List<Term>> GetAllTermsWithoutErrorAsync();
    
    Task<List<Term>?> GetTermsByCodeListIdAsync(int? codeListId);
    
    Task<List<TermDto>?> GetTermDtosByCodeListIdAsync(int? codeListId);
    
    Task<List<string?>> GetTermCodesByCodeListIdAsync(string? codeListId);

    Task<CodeListTerm?> GetCodeListTermByCodeValueAsync(string? codeListCode, string? codeValue);
    
    Task<Dictionary<string, CodeListTerm?>> GetTermDictionaryByCodeListCodeAsync(string? codeListCode);

    Task<int> DeleteTermAsync(TermDto termDto);
    
    Task<int> UpdateTermAsync(TermDto termDto);
    
    Task<TermDto> InsertTermAsync(Term term);
    
    Task<TermDto> InsertTermAsync(TermDto termDto);
    
    Task<int> InsertTermsAsync(List<Term> terms);
    
    Task<int> SaveTermsAsync(List<TermDto> terms);
}
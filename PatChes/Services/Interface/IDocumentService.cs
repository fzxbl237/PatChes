using System.Collections.Generic;
using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Settings;

namespace PatChes.Services.Interface;

public interface IDocumentService
{
    Task<List<DocumentDto>> GetAllDocumentDtosAsync();
    Task<List<DocumentDto>> GetAllDocumentDtosWithoutErrorAsync();
    Task<Dictionary<string, DocumentDto>> GetAllDocumentDtosWithoutErrorDictionaryAsync();
    Task<List<Document>> GetAllDocumentsWithoutErrorAsync();

    Task<List<Document>> GetAllDocumentsAsync();

    Task<Dictionary<string, string>> ConfirmDocumentReferenceAsync(DocumentDto document);

    Task<int> DeleteDocumentAsync(Document? document, bool clearReferences = true);
    
    Task<int> DeleteDocumentDtoAsync(DocumentDto? document, bool clearReferences = true);

    async Task<int> DeleteDocumentsAsync(IReadOnlyList<DocumentDto> documents, bool clearReferences = true)
    {
        var deleted = 0;
        foreach (var document in documents)
            deleted += await DeleteDocumentDtoAsync(document, clearReferences);
        return deleted;
    }

    Task<Document> InsertDocumentAsync(Document document);
    
    Task<DocumentDto> InsertDocumentAsync(DocumentDto documentDto);

    Task<int> UpdateDocumentAsync(Document document);
    
    Task<int> UpdateDocumentAsync(DocumentDto document);

    Task<List<TemplateDocument>> GetAvailableSettingDocumentsAsync();

    Task<int> ImportSettingDocumentsAsync(IReadOnlyList<int> templateDocumentIds);

    Task<int> SaveDocumentsAsync(List<DocumentDto> documents);
}

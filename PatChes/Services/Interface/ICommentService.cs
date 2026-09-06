using System.Collections.Generic;
using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Dto;

namespace PatChes.Services.Interface;

public interface ICommentService
{
    Task<List<CommentDto>> GetAllSdtmCommentsAsync();
    
    Task<List<CommentDto>> GetAllCommentDtosAsync();
    
    Task<List<CommentDto>> GetAllCommentDtosWithoutErrorAsync();

    Task<Dictionary<string, CommentDto>> GetAllCommentDtosWithoutErrorDictionaryAsync();
    
    Task<bool> CommentExistsAsync(string commentUniqueId);
    
    Task<List<Comment>> GetAllCommentsWithoutErrorAsync();
    
    Task<List<Comment>> GetAllCommentsAsync();

    Task<Dictionary<string,string>> ConfirmCommentRefenceAsync(Comment? comment);
    Task<HashSet<int>> GetReferencedCommentIdsAsync();
    
    Task<int> DeleteCommentAsync(Comment? comment, bool clearReferences = true);
    
    Task<Comment> InsertCommentAsync(Comment comment);
    
    Task<CommentDto> InsertCommentAsync(CommentDto commentDto);
    
    Task<Comment> UpdateCommentAsync(Comment comment);
    
    Task<Comment> UpdateCommentAsync(CommentDto comment);

    Task<int> SaveCommentsAsync(List<CommentDto> comments);
    
    List<CommentDto> GetAllSdtmComments();
}

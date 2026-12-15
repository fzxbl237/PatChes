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
    async Task<int> DeleteCommentsAsync(IReadOnlyList<Comment> comments, IReadOnlyDictionary<int, bool>? clearReferencesById = null)
    {
        var deleted = 0;
        var seen = new HashSet<int>();
        foreach (var comment in comments)
            if (comment.Id > 0 && seen.Add(comment.Id))
                deleted += await DeleteCommentAsync(
                    comment,
                    clearReferencesById == null || !clearReferencesById.TryGetValue(comment.Id, out var clear) || clear);
        return deleted;
    }
    
    Task<Comment> InsertCommentAsync(Comment comment);
    
    Task<CommentDto> InsertCommentAsync(CommentDto commentDto);
    
    Task<Comment> UpdateCommentAsync(Comment comment);
    
    Task<Comment> UpdateCommentAsync(CommentDto comment);

    Task<int> SaveCommentsAsync(List<CommentDto> comments);
    
    List<CommentDto> GetAllSdtmComments();
}

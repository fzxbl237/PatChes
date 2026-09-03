using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PatChes.Models.Dto;
using PatChes.Services.Interface;

namespace PatChes.Extensions;

public static class DtoIssueExtensions
{
    public static async Task RestoreIssuesAsync(this IIssueService issueService, IEnumerable<BaseDto> dtos, string entityType, Func<BaseDto, int> entityIdSelector)
    {
        var list = dtos.ToList();
        await issueService.RestoreErrorsAsync(list, entityType, entityIdSelector);
    }

    public static async Task SyncIssuesAsync(this IIssueService issueService, IEnumerable<BaseDto> dtos, string entityType, Func<BaseDto, int> entityIdSelector)
    {
        var items = dtos
            .Select(dto => (Dto: dto, EntityId: entityIdSelector(dto)))
            .Where(item => item.EntityId > 0)
            .ToList();
        await issueService.SyncErrorDictionariesAsync(items, entityType);
    }
}

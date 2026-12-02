using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using QualiTrack.DTOs;

namespace QualiTrack.Helpers;

public static class PaginationHelper
{
    public static async Task<PagedResult<T>> ToPagedResultAsync<T>(
        this IQueryable<T> query,
        int? pageNumber,
        int? pageSize)
    {
        if (pageNumber is null && pageSize is null)
        {
            var allItems = await query.ToListAsync();
            return new PagedResult<T> { Data = allItems, TotalCount = allItems.Count };
        }

        var number = pageNumber ?? 1;
        var size = pageSize ?? 10;
        if (number < 1 || size < 1 || size > 100)
            throw new ArgumentOutOfRangeException(nameof(pageSize), "pageNumber harus >= 1 dan pageSize harus antara 1 dan 100.");

        var count = await query.CountAsync();
        var items = await query  
            .Skip(checked((number - 1) * size))
            .Take(size)
            .ToListAsync();

        return new PagedResult<T>
        {
            CurrentPage = number,
            TotalPages = (int)Math.Ceiling(count / (double)size),
            PageSize = size,
            TotalCount = count,
            Data = items
        };
    }

    public static PagedResult<TDestination> Map<TSource, TDestination>(
        this PagedResult<TSource> source,
        Func<TSource, TDestination> mapper)
    {
        return new PagedResult<TDestination>
        {
            CurrentPage = source.CurrentPage,
            TotalPages = source.TotalPages,
            PageSize = source.PageSize,
            TotalCount = source.TotalCount,
            Data = source.Data.Select(mapper).ToList()
        };
    }

    public static void SetPaginationHeaders<T>(
        this HttpResponse response,
        PagedResult<T> result,
        int? pageNumber,
        int? pageSize)
    {
        if (!pageNumber.HasValue && !pageSize.HasValue)
            return;

        response.Headers["X-Total-Count"] = result.TotalCount.ToString();
        response.Headers["X-Total-Pages"] = result.TotalPages.ToString();
        response.Headers["X-Current-Page"] = result.CurrentPage.ToString();
        response.Headers["X-Page-Size"] = result.PageSize.ToString();
    }
}

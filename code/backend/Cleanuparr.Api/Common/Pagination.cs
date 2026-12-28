namespace Cleanuparr.Api.Common;

/// <summary>
/// Page size limits for paginated endpoints.
/// </summary>
public static class Pagination
{
    /// <summary>
    /// Page size used when the request asks for less than 1.
    /// </summary>
    public const int DefaultPageSize = 50;

    /// <summary>
    /// Largest page size a request can get.
    /// </summary>
    public const int MaxPageSize = 500;

    /// <summary>
    /// Clamps a requested page size.
    /// Below 1 returns <see cref="DefaultPageSize"/>; above <see cref="MaxPageSize"/> returns <see cref="MaxPageSize"/>.
    /// </summary>
    /// <param name="pageSize">Page size from the request.</param>
    /// <returns>The page size to query with.</returns>
    public static int NormalizePageSize(int pageSize)
    {
        if (pageSize < 1)
        {
            return DefaultPageSize;
        }

        if (pageSize > MaxPageSize)
        {
            return MaxPageSize;
        }

        return pageSize;
    }

    /// <summary>
    /// Computes how many rows to skip for a page.
    /// The product is computed as <see cref="long"/> so a huge page cannot wrap into a negative offset,
    /// and the result is capped at <see cref="int.MaxValue"/>.
    /// </summary>
    /// <param name="page">Page number, already clamped to at least 1.</param>
    /// <param name="pageSize">Normalized page size.</param>
    /// <returns>The offset to skip.</returns>
    public static int CalculateSkip(int page, int pageSize)
    {
        if (page <= 1)
        {
            return 0;
        }

        long skip = ((long)page - 1) * pageSize;

        return skip > int.MaxValue ? int.MaxValue : (int)skip;
    }
}

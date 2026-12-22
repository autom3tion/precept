using Microsoft.AspNetCore.Http;

namespace Precept.Dashboard.Projects;

/// <summary>Reads a request's body up to a limit.</summary>
internal static class RequestBody
{
    /// <summary>The body, or null when it is larger than <paramref name="limit"/>.</summary>
    public static async Task<byte[]?> ReadAsync(HttpContext context, int limit)
    {
        if (context.Request.ContentLength > limit)
        {
            return null;
        }

        // Read to one byte past the limit, so a body sent without a length is refused all the same.
        var buffer = new byte[limit + 1];
        var length = await context.Request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, context.RequestAborted);

        return length > limit ? null : buffer[..length];
    }
}

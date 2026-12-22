using System.Text;
using Microsoft.AspNetCore.Http;

namespace Precept.Dashboard.Projects;

/// <summary><c>POST /api/variables-file</c>: the file in the body, what it holds in the answer.</summary>
internal static class VariablesImportEndpoint
{
    public static async Task HandleAsync(HttpContext context) => await (await ReadAsync(context)).ExecuteAsync(context);

    internal static async Task<IResult> ReadAsync(HttpContext context)
    {
        if (context.Request.ContentLength > VariablesImportReader.MaxBytes)
        {
            return TooBig();
        }

        // Read to one byte past the limit, so a body sent without a length is refused all the same.
        var buffer = new byte[VariablesImportReader.MaxBytes + 1];
        var length = 0;
        int read;
        while (length < buffer.Length && (read = await context.Request.Body.ReadAsync(buffer.AsMemory(length), context.RequestAborted)) > 0)
        {
            length += read;
        }

        if (length > VariablesImportReader.MaxBytes)
        {
            return TooBig();
        }

        string text;
        try
        {
            text = VariablesFile.Decode(new MemoryStream(buffer, 0, length));
        }
        catch (DecoderFallbackException)
        {
            return Results.Json(new VariablesImport([], [], "The file is not UTF-8 text."), DashboardProtocol.Json);
        }

        return Results.Json(VariablesImportReader.Read(text), DashboardProtocol.Json);
    }

    private static IResult TooBig() =>
        Results.Json(new VariablesImport([], [], $"The file is larger than {VariablesImportReader.MaxBytes / 1024} KB, which no variables file is."),
            DashboardProtocol.Json, statusCode: StatusCodes.Status413PayloadTooLarge);
}

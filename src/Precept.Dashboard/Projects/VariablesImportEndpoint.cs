using System.Text;
using Microsoft.AspNetCore.Http;

namespace Precept.Dashboard.Projects;

/// <summary><c>POST /api/variables-file</c>: the file in the body, what it holds in the answer.</summary>
internal static class VariablesImportEndpoint
{
    public static async Task HandleAsync(HttpContext context) => await (await ReadAsync(context)).ExecuteAsync(context);

    internal static async Task<IResult> ReadAsync(HttpContext context)
    {
        if (await RequestBody.ReadAsync(context, VariablesImportReader.MaxBytes) is not { } body)
        {
            return TooBig();
        }

        string text;
        try
        {
            text = VariablesFile.Decode(new MemoryStream(body));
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

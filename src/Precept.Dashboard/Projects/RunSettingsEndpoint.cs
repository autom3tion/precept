using System.Text;
using Microsoft.AspNetCore.Http;

namespace Precept.Dashboard.Projects;

/// <summary><c>POST /api/runsettings</c>: the file's text in the body, what it holds in the answer.</summary>
internal static class RunSettingsEndpoint
{
    public static async Task HandleAsync(HttpContext context) => await (await ReadAsync(context)).ExecuteAsync(context);

    internal static async Task<IResult> ReadAsync(HttpContext context)
    {
        if (context.Request.ContentLength > RunSettingsReader.MaxBytes)
        {
            return TooBig();
        }

        // Read to one byte past the limit, so a body sent without a length is refused all the same.
        var buffer = new byte[RunSettingsReader.MaxBytes + 1];
        var length = 0;
        int read;
        while (length < buffer.Length && (read = await context.Request.Body.ReadAsync(buffer.AsMemory(length), context.RequestAborted)) > 0)
        {
            length += read;
        }

        if (length > RunSettingsReader.MaxBytes)
        {
            return TooBig();
        }

        string xml;
        try
        {
            xml = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(buffer, 0, length).TrimStart('﻿');
        }
        catch (DecoderFallbackException)
        {
            return Results.Json(new RunSettingsImport([], [], "The file is not UTF-8 text."), DashboardProtocol.Json);
        }

        return Results.Json(RunSettingsReader.Read(xml), DashboardProtocol.Json);
    }

    private static IResult TooBig() =>
        Results.Json(new RunSettingsImport([], [], $"The file is larger than {RunSettingsReader.MaxBytes / 1024} KB, which no .runsettings is."),
            DashboardProtocol.Json, statusCode: StatusCodes.Status413PayloadTooLarge);
}

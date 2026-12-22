using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Precept.Dashboard.Projects;

/// <summary>
/// <c>POST /api/shared-string/open</c> and <c>/make</c>: variables in and out as an encrypted string.
/// </summary>
/// <remarks>
/// Here and not in the page, which is never sent a saved secret and so could not encrypt one. The
/// passphrase arrives in a body, not an address, and is neither kept nor written anywhere.
/// </remarks>
internal static class SharedStringEndpoint
{
    /// <summary>Opens a string for the page to review. Nothing is saved.</summary>
    public static async Task OpenAsync(HttpContext context)
    {
        var request = await ReadAsync<SharedStringOpen>(context);
        var answer = request is { Text: not null, Passphrase: not null }
            ? Open(request)
            : new VariablesImport([], [], "The request could not be read, or the string is too long.");

        await Results.Json(answer, DashboardProtocol.Json).ExecuteAsync(context);
    }

    /// <summary>Makes a string of one saved set.</summary>
    public static async Task MakeAsync(HttpContext context, Func<string, ProjectView?> find, VariableStore variables)
    {
        var request = await ReadAsync<SharedStringMake>(context);
        var answer = request is not { Id: not null, Passphrase: not null }
            ? new SharedStringAnswer(null, "The request could not be read.")
            : find(request.Id) is { Facts: { } facts } project
                ? Make(facts, project.Path, request.Environment, request.Passphrase, variables)
                : new SharedStringAnswer(null, "The project is not ready.");

        await Results.Json(answer, DashboardProtocol.Json).ExecuteAsync(context);
    }

    private static VariablesImport Open(SharedStringOpen request)
    {
        var (variables, problem) = SharedVariables.Decode(request.Text, request.Passphrase);

        // All of them: the string says nothing about which are secret, and the extension keeps every one as if it were.
        return problem is null
            ? VariablesImportReader.Take(variables, _ => true, "The string holds no variables.")
            : new VariablesImport([], [], problem);
    }

    /// <summary>
    /// The variables a run on <paramref name="environment"/> gets, the every-environment ones
    /// included: whoever opens the string may have no such set to go under it.
    /// </summary>
    internal static SharedStringAnswer Make(ProjectFacts facts, string projectPath, string? environment, string passphrase, VariableStore variables)
    {
        if (passphrase.Length < SharedStringHeader.MinPassphraseLength)
        {
            return new SharedStringAnswer(null, $"Use a passphrase of at least {SharedStringHeader.MinPassphraseLength} characters.");
        }

        if (environment is not null && !facts.Environments.Contains(environment, StringComparer.Ordinal))
        {
            return new SharedStringAnswer(null, "The project has no such environment.");
        }

        var resolved = variables.Resolve(projectPath, environment);

        return resolved.Problem is { } problem ? new SharedStringAnswer(null, problem)
            : resolved.Variables.Count == 0 ? new SharedStringAnswer(null, "There are no variables saved to share.")
            : new SharedStringAnswer(SharedVariables.Encode(facts.Name, environment ?? "", resolved.Variables, passphrase), null);
    }

    private static async Task<T?> ReadAsync<T>(HttpContext context)
        where T : class
    {
        try
        {
            return await RequestBody.ReadAsync(context, VariablesImportReader.MaxBytes) is { } body
                ? JsonSerializer.Deserialize<T>(body, DashboardProtocol.Json)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

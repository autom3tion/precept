using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Precept.Dashboard.Client.Connection;
using Precept.Dashboard.Client.Wire;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard.Client.Catalog;

/// <summary>
/// Has the dashboard open and make encrypted strings of variables, behind the page key. The page is
/// never sent a saved secret, so it could not make one itself. Never throws: a failure is a problem
/// in the answer.
/// </summary>
internal sealed class SharedStrings(PageKey key, HttpClient http)
{
    public async Task<VariablesImport> OpenAsync(string text, string passphrase)
    {
        var (answer, problem) = await PostAsync("open", new SharedStringOpen(text, passphrase), WireJson.Default.SharedStringOpen, WireJson.Default.VariablesImport);
        return answer ?? new VariablesImport([], [], problem);
    }

    public async Task<SharedStringAnswer> MakeAsync(string projectId, string? environment, string passphrase)
    {
        var (answer, problem) = await PostAsync("make", new SharedStringMake(projectId, environment, passphrase), WireJson.Default.SharedStringMake, WireJson.Default.SharedStringAnswer);
        return answer ?? new SharedStringAnswer(null, problem);
    }

    /// <summary>
    /// What the reader should know before putting a string's variables into the open set, or null when
    /// it was made for exactly that. Never a refusal: they may well mean to copy them across.
    /// </summary>
    public static string? Mismatch(SharedStringHeader header, string project, string? environment)
    {
        List<string> notes = [];
        if (!string.Equals(header.Project, project, StringComparison.Ordinal))
        {
            notes.Add($"It was made for the project {header.Project}, not {project}.");
        }

        if (header.Environment.Length == 0)
        {
            notes.Add(environment is null
                ? "It names no environment. Here, every environment will get these variables."
                : $"It names no environment, and these variables will go to {environment}.");
        }
        else if (!string.Equals(header.Environment, environment, StringComparison.Ordinal))
        {
            notes.Add($"It was made for {header.Environment}, and these variables will go to {environment ?? "every environment"}. Pick another set above to change that.");
        }

        return notes.Count == 0 ? null : string.Join(" ", notes);
    }

    private async Task<(TAnswer? Answer, string? Problem)> PostAsync<TRequest, TAnswer>(string action, TRequest body, JsonTypeInfo<TRequest> requestType, JsonTypeInfo<TAnswer> answerType)
        where TAnswer : class
    {
        try
        {
            using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body, requestType));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/shared-string/{action}") { Content = content };
            request.Headers.Add("X-Precept-Key", key.Current);

            using var response = await http.SendAsync(request);
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                return (null, "The dashboard did not accept this page's key. Open the link precept-dashboard printed.");
            }

            return JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(), answerType) is { } answer
                ? (answer, null)
                : (null, "The dashboard sent no answer.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
        {
            return (null, $"The dashboard could not be asked: {ex.Message}");
        }
    }
}

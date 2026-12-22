using System.Net.Http.Headers;
using System.Text.Json;
using Precept.Dashboard.Client.Connection;
using Precept.Dashboard.Client.Wire;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard.Client.Catalog;

/// <summary>
/// Sends a <c>.runsettings</c> or <c>.env</c> file to the dashboard to be read, behind the page key, and returns what
/// it holds. Over HTTP rather than the socket, whose commands are capped well below a file's size once
/// JSON has escaped its markup. Never throws: a failure is a <see cref="VariablesImport.Problem"/>.
/// </summary>
internal sealed class VariablesUpload(PageKey key, HttpClient http)
{
    /// <summary>The dashboard's own limit, checked here first so a large file is not read into the page.</summary>
    public const long MaxBytes = 256 * 1024;

    public async Task<VariablesImport> ReadAsync(Stream file)
    {
        try
        {
            using var content = new StreamContent(file);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/variables-file") { Content = content };
            request.Headers.Add("X-Precept-Key", key.Current);

            using var response = await http.SendAsync(request);
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                return Failed("The dashboard did not accept this page's key. Open the link precept-dashboard printed.");
            }

            var json = await response.Content.ReadAsStringAsync();
            return JsonSerializer.Deserialize(json, WireJson.Default.VariablesImport) ?? Failed("The dashboard sent no answer.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
        {
            return Failed($"The file could not be read: {ex.Message}");
        }
    }

    private static VariablesImport Failed(string problem) => new([], [], problem);
}

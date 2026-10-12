using Microsoft.AspNetCore.Http;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard;

/// <summary>A run that dialled in: the checks only a socket needs, then the conversation every run has.</summary>
internal static class RunEndpoint
{
    public static async Task HandleAsync(
        HttpContext context, string token, SessionStore store, UiHub hub, ProjectsHub projects, CancellationToken stopping)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        // A run is never a browser page. Refusing anything that carries an Origin means a site open
        // in the same browser cannot even reach the token check.
        if (!string.IsNullOrEmpty(context.Request.Headers.Origin.ToString()))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        await RunConversation.ServeAsync(new WebSocketRunChannel(socket), token, store, hub, projects, stopping);
    }
}

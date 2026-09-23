using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

// Plays an open dashboard tab: watches every live session as a thumbnail and the first one in full,
// the way the page does with a run selected and one test open. Runs until killed.
var port = int.Parse(args[0]);
using var socket = new ClientWebSocket();
socket.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{port}");
await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ui"), CancellationToken.None);

var buffer = new byte[1 << 20];
var frames = 0;
string? full = null;

while (socket.State == WebSocketState.Open)
{
    using var message = new MemoryStream();
    WebSocketReceiveResult result;
    do
    {
        result = await socket.ReceiveAsync(buffer, CancellationToken.None);
        message.Write(buffer, 0, result.Count);
    }
    while (!result.EndOfMessage);

    if (result.MessageType == WebSocketMessageType.Binary)
    {
        if (++frames % 100 == 0)
        {
            Console.Error.WriteLine($"viewer: {frames} frames");
        }

        continue;
    }

    using var doc = JsonDocument.Parse(message.ToArray());
    var root = doc.RootElement;
    if (root.GetProperty("kind").GetString() != "message" || root.GetProperty("message").GetProperty("type").GetString() != "liveSessionAttached")
    {
        continue;
    }

    var run = root.GetProperty("session").GetString();
    var inner = root.GetProperty("message");
    var testId = inner.GetProperty("testId").GetString();
    var name = inner.GetProperty("session").GetString();
    var mode = full is null || full == testId ? "full" : "thumb";
    full ??= testId;

    // The page asks for a thumbnail of every running session; the open test's session goes full.
    var command = JsonSerializer.Serialize(new { kind = "watch", run, testId, name, mode });
    await socket.SendAsync(Encoding.UTF8.GetBytes(command), WebSocketMessageType.Text, true, CancellationToken.None);
}

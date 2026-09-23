using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

// Plays an open dashboard tab: watches every live session as a thumbnail and the first one in full,
// the way the page does with a run selected and one test open. Runs until killed.
// A second argument of "all-full" instead watches every attached session in full mode — the
// informational stress condition that proves the benchmark can see frame-shipping cost at all.
var port = int.Parse(args[0]);
var allFull = args.Length > 1 && args[1] == "all-full";

// The dashboard's own address file carries the key: reading it is how any browser, this viewer
// included, gets in without the key ever appearing on a command line.
var addressFile = Environment.GetEnvironmentVariable("PRECEPT_DASHBOARD_FILE")
    ?? throw new InvalidOperationException("PRECEPT_DASHBOARD_FILE is not set.");
using var addressDoc = JsonDocument.Parse(File.ReadAllText(addressFile));
var key = addressDoc.RootElement.GetProperty("key").GetString();

using var socket = new ClientWebSocket();
socket.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{port}");
socket.Options.SetRequestHeader("Cookie", $"precept_dashboard={key}");
await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ui"), CancellationToken.None);

var buffer = new byte[1 << 20];
var frames = 0;
string? full = null;

// A fresh connection replays every message the dashboard still holds for every run it remembers,
// in the order the run originally sent them — testStarting/snapshot and liveSessionAttached
// always ahead of that same test's testFinished, whether the run is long finished or the one we
// are about to watch live. So a liveSessionAttached cannot be trusted alone: by the time its
// testFinished arrives, moments later in a finished run's replay, this must undo whatever watch
// the attach asked for. The real page never has this problem — it recomputes desiredWatches from
// final state on its own render cadence — but this viewer processes one message at a time, so it
// corrects itself the way the page corrects a test that stops running: with unwatch.
var running = new HashSet<(string Run, string TestId)>();
var watched = new HashSet<(string Run, string TestId)>();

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
    if (root.GetProperty("kind").GetString() != "message")
    {
        continue;
    }

    var run = root.GetProperty("session").GetString()!;
    var inner = root.GetProperty("message");
    var type = inner.GetProperty("type").GetString();

    // A run's very first message bundles its already-known tests as one snapshot, state included,
    // rather than a testStarting per test — the same distinction app.js's apply() makes.
    if (type is "snapshot")
    {
        foreach (var row in inner.GetProperty("tests").EnumerateArray())
        {
            if (row.GetProperty("state").GetString() == "running")
            {
                running.Add((run, row.GetProperty("testId").GetString()!));
            }
        }

        continue;
    }

    if (type is "testStarting")
    {
        running.Add((run, inner.GetProperty("testId").GetString()!));
        continue;
    }

    if (type is "testFinished")
    {
        var finishedId = inner.GetProperty("testId").GetString()!;
        running.Remove((run, finishedId));
        if (watched.Remove((run, finishedId)))
        {
            var unwatch = JsonSerializer.Serialize(new { kind = "unwatch", run, testId = finishedId, name = "" });
            await socket.SendAsync(Encoding.UTF8.GetBytes(unwatch), WebSocketMessageType.Text, true, CancellationToken.None);
        }

        continue;
    }

    if (type is not "liveSessionAttached")
    {
        continue;
    }

    var testId = inner.GetProperty("testId").GetString()!;
    if (!running.Contains((run, testId)))
    {
        continue;
    }

    var name = inner.GetProperty("session").GetString();
    var mode = allFull || full is null || full == testId ? "full" : "thumb";
    full ??= testId;

    // The page asks for a thumbnail of every running session; the open test's session goes full.
    var command = JsonSerializer.Serialize(new { kind = "watch", run, testId, name, mode });
    await socket.SendAsync(Encoding.UTF8.GetBytes(command), WebSocketMessageType.Text, true, CancellationToken.None);
    watched.Add((run, testId));
}

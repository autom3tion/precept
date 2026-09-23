using System.Text;
using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard protocol")]
[TestCategory("unit")]
public class DashboardProtocolTests
{
    private static string Json(DashboardMessage message) => Encoding.UTF8.GetString(DashboardProtocol.Serialize(message));

    [Test("Every message survives a round trip as its own type")]
    public void RoundTrips()
    {
        DashboardMessage[] messages =
        [
            new HelloMessage { Token = "t", Protocol = 1, RunId = "r", TestCount = 3, StartTime = DateTimeOffset.UnixEpoch },
            new WelcomeMessage { Protocol = 1 },
            new RejectedMessage { Reason = "token", Protocol = 1 },
            new SnapshotMessage
            {
                Tests = [new DashboardTestRow { TestId = "a", State = DashboardTestState.Running, MaxAttempts = 2 }],
                Logs = [new DashboardLogEntry { TestId = "a", Lines = ["one"] }],
                Sessions = [new DashboardLiveSession { TestId = "a", Session = "", Kind = "chromium" }],
            },
            new TestStartingMessage { TestId = "a", MaxAttempts = 2, Categories = ["smoke"] },
            new AttemptStartingMessage { TestId = "a", Attempt = 2 },
            new LogMessage { Entries = [new DashboardLogEntry { TestId = "a", Attempt = 2, Lines = ["x", "y"] }] },
            new TestFinishedMessage
            {
                TestId = "a",
                Outcome = PreceptOutcome.Failed,
                Failure = new DashboardFailure { Type = "T", Message = "m" },
                Artifacts = [new DashboardArtifact { Path = "/tmp/a.png", Description = "a" }],
            },
            new LiveSessionAttachedMessage { TestId = "a", Session = "admin", Kind = "chromium" },
            new LiveSessionDetachedMessage { TestId = "a", Session = "admin" },
            new DroppedMessage { Count = 4 },
            new RunFinishedMessage { Passed = 1, Failed = 2 },
        ];

        foreach (var message in messages)
        {
            var back = DashboardProtocol.Deserialize(DashboardProtocol.Serialize(message));

            Check.Equal(message.GetType(), back?.GetType(), $"{message.GetType().Name} comes back as itself");
            Check.Equal(Json(message), Json(back!), $"{message.GetType().Name} keeps every field");
        }
    }

    [Test("The type is written as a camel-case discriminator")]
    public void WritesTheDiscriminator() =>
        Check.Contains("\"type\":\"testStarting\"", Json(new TestStartingMessage { TestId = "a" }), "the page and the run switch on this field");

    [Test("Outcomes are written as words")]
    public void OutcomesAreWords() =>
        Check.Contains("\"outcome\":\"failed\"", Json(new TestFinishedMessage { Outcome = PreceptOutcome.Failed }), "a number would tie the page to the enum's order");

    [Test("An unknown message type is read as a plain message, not an error")]
    public void UnknownTypesAreIgnored()
    {
        var back = DashboardProtocol.Deserialize("""{"type":"somethingNew","x":1}"""u8);

        Check.True(back is not null && back.GetType() == typeof(DashboardMessage), "a newer peer's message must not break an older one");
    }

    [Test("Unknown fields are ignored and the type may come after them")]
    public void UnknownFieldsAreIgnored()
    {
        var back = DashboardProtocol.Deserialize("""{"count":3,"future":true,"type":"dropped"}"""u8) as DroppedMessage;

        Check.Equal(3, back?.Count, "fields are read whatever their order and whatever else is present");
    }

    [Test("Malformed JSON is read as nothing rather than thrown")]
    public void MalformedIsNull() =>
        Check.True(DashboardProtocol.Deserialize("{not json"u8) is null, "a broken peer costs one message, not the connection's reader");

    [Test("The live view messages survive a round trip")]
    public void LiveViewMessagesRoundTrip()
    {
        DashboardMessage[] messages =
        [
            new WatchMessage { TestId = "a", Session = "admin", Mode = DashboardStreamMode.Full },
            new UnwatchMessage { All = true },
            new StreamStartedMessage { StreamId = 7, TestId = "a", Session = "", Mode = DashboardStreamMode.Thumb },
            new StreamEndedMessage { StreamId = 7, TestId = "a", Session = "", Reason = "unwatched" },
        ];

        foreach (var message in messages)
        {
            var back = DashboardProtocol.Deserialize(DashboardProtocol.Serialize(message));
            Check.Equal(message, back, $"{message.GetType().Name} reads back as itself");
        }

        Check.Contains("\"type\":\"streamStarted\"", Encoding.UTF8.GetString(DashboardProtocol.Serialize(messages[2])), "camel-case discriminator");
    }

    [Test("The frame header is twenty little-endian bytes in front of the JPEG")]
    public void FrameHeaderRoundTrips()
    {
        var header = new DashboardFrameHeader(StreamId: 0x01020304, Sequence: 9, Width: 320, Height: 180, Timestamp: 1_758_000_000_123);
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xD9];

        var encoded = DashboardFrameHeader.Encode(header, jpeg);

        Check.Equal(DashboardFrameHeader.Size + jpeg.Length, encoded.Length, "header then image");
        Check.Equal((byte)0x04, encoded[0], "stream id is little-endian");
        Check.True(DashboardFrameHeader.TryRead(encoded, out var read), "a whole header reads");
        Check.Equal(header, read, "every field survives");
        Check.True(encoded.AsSpan(DashboardFrameHeader.Size).SequenceEqual(jpeg), "the image follows untouched");
        Check.False(DashboardFrameHeader.TryRead(encoded.AsSpan(0, 19), out _), "a short message is not a frame");
    }
}

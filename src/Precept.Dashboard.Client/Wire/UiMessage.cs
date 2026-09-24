using System.Text.Json.Serialization;

namespace Precept.Dashboard.Client.Wire;

/// <summary>
/// One text message from the dashboard to this page, told apart by <c>kind</c>. A kind this page does
/// not handle yet reads as this base record and is ignored, the same rule the run protocol follows.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind", IgnoreUnrecognizedTypeDiscriminators = true)]
[JsonDerivedType(typeof(SessionMessage), "session")]
[JsonDerivedType(typeof(RemovedMessage), "removed")]
[JsonDerivedType(typeof(RunMessage), "message")]
[JsonDerivedType(typeof(ReplayedMessage), "replayed")]
internal record UiMessage;

/// <summary>A run appeared or its status changed.</summary>
internal sealed record SessionMessage(SessionView Session) : UiMessage;

/// <summary>The dashboard forgot a run: it keeps the newest twenty.</summary>
internal sealed record RemovedMessage(string Id) : UiMessage;

/// <summary>One of a run's own messages, exactly as the run sent it.</summary>
internal sealed record RunMessage(string Session, DashboardMessage Message) : UiMessage;

/// <summary>The end of the catch-up the dashboard sends a page that has just connected.</summary>
internal sealed record ReplayedMessage : UiMessage;

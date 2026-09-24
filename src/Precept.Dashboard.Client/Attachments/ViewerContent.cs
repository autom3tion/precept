using Precept.Dashboard.Client.Browser;

namespace Precept.Dashboard.Client.Attachments;

/// <summary>What a viewer shows: a <c>blob:</c> URL for an image or a video, or the start of a text file.</summary>
public sealed record ViewerContent(string? Url, FetchedText? Text);

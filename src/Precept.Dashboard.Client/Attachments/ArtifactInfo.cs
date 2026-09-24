using System.Text.RegularExpressions;

namespace Precept.Dashboard.Client.Attachments;

/// <summary>How the page can show a file a test attached.</summary>
public enum ArtifactKind
{
    /// <summary>A Playwright trace: opens in Playwright's viewer, in a tab of its own.</summary>
    Trace,
    Image,
    Video,
    Text,

    /// <summary>Anything else: the page shows its path and nothing more.</summary>
    Other,
}

/// <summary>What the page says about one artifact: its kind, the name to show, and which attempt wrote it.</summary>
public sealed partial record ArtifactInfo(string Path, ArtifactKind Kind, string Name, string? Attempt, string Extension)
{
    private static readonly Dictionary<string, ArtifactKind> KindsByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        ["png"] = ArtifactKind.Image, ["jpg"] = ArtifactKind.Image, ["jpeg"] = ArtifactKind.Image,
        ["gif"] = ArtifactKind.Image, ["webp"] = ArtifactKind.Image, ["svg"] = ArtifactKind.Image,
        ["webm"] = ArtifactKind.Video, ["mp4"] = ArtifactKind.Video,
        ["txt"] = ArtifactKind.Text, ["log"] = ArtifactKind.Text, ["json"] = ArtifactKind.Text,
        ["xml"] = ArtifactKind.Text, ["har"] = ArtifactKind.Text, ["csv"] = ArtifactKind.Text,
        ["md"] = ArtifactKind.Text, ["html"] = ArtifactKind.Text, ["htm"] = ArtifactKind.Text,
    };

    /// <summary>The file name alone, whichever separator the run's machine uses.</summary>
    public string FileName => FileNameOf(Path);

    /// <summary>What opening it does, as the tile says.</summary>
    public string? Hint => Kind switch
    {
        ArtifactKind.Trace => "opens in a new tab",
        ArtifactKind.Image or ArtifactKind.Video => "opens here",
        ArtifactKind.Text => "opens as text",
        _ => null,
    };

    /// <summary>The picture a tile shows until, for an image, the image itself arrives.</summary>
    public string Icon => Kind switch
    {
        ArtifactKind.Trace => "trace",
        ArtifactKind.Video => "video",
        ArtifactKind.Image => "image",
        _ when Extension == "HAR" => "network",
        _ => "text",
    };

    internal static ArtifactInfo From(DashboardArtifact artifact)
    {
        var extension = ExtensionOf(artifact.Path);
        var (name, attempt) = Label(artifact);
        return new ArtifactInfo(artifact.Path, KindOf(artifact, extension), name, attempt, extension.ToUpperInvariant());
    }

    // Precept.Web names its trace trace.zip (trace-{session}.zip for a named session) and describes it
    // as "Playwright trace"; either is enough, so a trace a suite attached itself is found too.
    private static ArtifactKind KindOf(DashboardArtifact artifact, string extension)
    {
        if (extension.Equals("zip", StringComparison.OrdinalIgnoreCase) &&
            (FileNameOf(artifact.Path).Contains("trace", StringComparison.OrdinalIgnoreCase) ||
             artifact.Description.EndsWith("Playwright trace", StringComparison.Ordinal)))
        {
            return ArtifactKind.Trace;
        }

        return KindsByExtension.GetValueOrDefault(extension, ArtifactKind.Other);
    }

    // The runner prefixes a retried test's files with the attempt that wrote them.
    private static (string Name, string? Attempt) Label(DashboardArtifact artifact)
    {
        var match = AttemptPrefix().Match(artifact.Description);
        if (match.Success)
        {
            return (match.Groups[3].Value, $"Attempt {match.Groups[1].Value} of {match.Groups[2].Value}");
        }

        return (artifact.Description.Length > 0 ? artifact.Description : FileNameOf(artifact.Path), null);
    }

    private static string FileNameOf(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    private static string ExtensionOf(string path)
    {
        var name = FileNameOf(path);
        var dot = name.LastIndexOf('.');
        return dot < 0 ? "" : name[(dot + 1)..];
    }

    [GeneratedRegex(@"^\[Attempt (\d+) of (\d+)\] (.*)$")]
    private static partial Regex AttemptPrefix();
}

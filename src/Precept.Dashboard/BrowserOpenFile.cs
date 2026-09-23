using System.Text.Json;

namespace Precept.Dashboard;

/// <summary>
/// A page on disk that sends the browser on to the keyed link. The dashboard opens this file rather
/// than the link, because whatever opens a browser (<c>open</c>, <c>xdg-open</c>, <c>start</c>, and a
/// browser it starts) keeps its address in its arguments, which every account on the machine can read.
/// </summary>
/// <remarks>
/// Owner-only, like the address file beside it. Left behind by a crash it is harmless: nobody else
/// can read it, and the key in it stops working when the next dashboard starts.
/// </remarks>
internal static class BrowserOpenFile
{
    /// <summary><c>dashboard.json</c>'s is <c>dashboard-open.html</c>, so two address files never share one.</summary>
    public static string PathBeside(string addressFile)
    {
        var full = Path.GetFullPath(addressFile);
        return Path.Combine(Path.GetDirectoryName(full)!, Path.GetFileNameWithoutExtension(full) + "-open.html");
    }

    public static void Write(string path, DashboardAddress address)
    {
        // The link goes in as a JSON string, which is also a valid script string: the key is
        // base64url today, and this keeps the page right whatever the key is made of tomorrow.
        var link = JsonSerializer.Serialize(address.PageUrlWithKey).Replace("</", "<\\/", StringComparison.Ordinal);
        var html = $$"""
            <!doctype html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="referrer" content="no-referrer">
              <title>Precept dashboard</title>
              <script>location.replace({{link}});</script>
            </head>
            <body><p>Opening the Precept dashboard…</p></body>
            </html>
            """;

        // Written beside and moved into place, like the address file; deleted first because a create
        // mode applies only to a file that does not exist yet.
        var temporary = path + ".tmp";
        File.Delete(temporary);

        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var writer = new StreamWriter(temporary, options))
        {
            writer.Write(html);
        }

        File.Move(temporary, path, overwrite: true);
    }

    public static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Harmless if left; see the remarks above.
        }
    }
}

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Precept.Dashboard;

/// <summary>Where a running dashboard listens, and the token a run must present to it.</summary>
internal sealed record DashboardAddress(int Port, string Token, int Protocol, int Pid, string Version, string Key = "")
{
    [JsonIgnore]
    public Uri RunsUri => new($"ws://127.0.0.1:{Port}/runs");

    [JsonIgnore]
    public string PageUrl => $"http://127.0.0.1:{Port}/";

    // An older dashboard's address file carries no key, since Key deserializes empty when the
    // property is missing; there is then nothing to exchange, so the plain page URL is right.
    [JsonIgnore]
    public string PageUrlWithKey => string.IsNullOrEmpty(Key) ? PageUrl : $"http://127.0.0.1:{Port}/?key={Key}";
}

/// <summary>
/// The file a running dashboard announces itself in. Runs find the dashboard by reading it, so no
/// test process ever has to listen on a port.
/// </summary>
internal static class DashboardAddressFile
{
    public const string PathVariable = "PRECEPT_DASHBOARD_FILE";

    public static string ResolvePath(Func<string, string?>? environment = null)
    {
        var overridden = (environment ?? System.Environment.GetEnvironmentVariable)(PathVariable);

        return string.IsNullOrWhiteSpace(overridden)
            ? Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".precept", "dashboard.json")
            // Made absolute once, here: the dashboard and a run usually start in different
            // directories, and a relative path would name a different file for each of them.
            : Path.GetFullPath(overridden);
    }

    /// <summary>
    /// The address in <paramref name="path"/>, or <see langword="null"/> when the file is missing,
    /// unreadable or malformed, or was left by a dashboard that is no longer running.
    /// </summary>
    public static DashboardAddress? TryRead(string path, Func<int, bool>? isAlive = null)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var address = JsonSerializer.Deserialize<DashboardAddress>(File.ReadAllBytes(path), DashboardProtocol.Json);
            if (address is null || address.Port <= 0 || string.IsNullOrEmpty(address.Token))
            {
                return null;
            }

            return (isAlive ?? IsProcessAlive)(address.Pid) ? address : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static void Write(string path, DashboardAddress address)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        // Written beside and moved into place, so a run polling the file never reads half of it.
        // Deleted first because a create mode applies only to a file that does not exist yet.
        var temporary = path + ".tmp";
        File.Delete(temporary);

        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(temporary, options))
        {
            JsonSerializer.Serialize(stream, address, DashboardProtocol.Json);
        }

        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>
    /// Removes the file if it still names <paramref name="pid"/>. A second dashboard may have
    /// replaced it since, and its file is not this one's to delete.
    /// </summary>
    public static void Delete(string path, int pid)
    {
        try
        {
            if (TryRead(path, _ => true) is { } address && address.Pid == pid)
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leaving it is harmless: its pid is dead once this process exits, and dead means absent.
        }
    }

    internal static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }
}

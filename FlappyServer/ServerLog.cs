namespace FlappyServer;

/// <summary>
/// Every server console line gets a timestamp: unRAID's docker log view shows
/// container output as-is, so without this the lobby join/leave/round lines
/// (and the asset/record warnings) arrive as a bare stream with no way to
/// tell WHEN anything happened. Local time with the offset is stamped on the
/// line itself — the container's clock is whatever the host says it is.
/// </summary>
internal static class ServerLog
{
    public static void Info(string message) => Write(message, error: false);

    public static void Error(string message) => Write(message, error: true);

    private static void Write(string message, bool error)
    {
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} {message}";
        if (error) Console.Error.WriteLine(line);
        else Console.Out.WriteLine(line);
    }
}
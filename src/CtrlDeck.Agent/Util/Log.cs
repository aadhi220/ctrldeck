using System.Globalization;
using System.Text;

namespace CtrlDeck.Agent.Util;

/// <summary>
/// Small rolling file log: one file per day (agent-yyyyMMdd.log), the newest 7 kept.
/// Does nothing until <see cref="Initialize"/> is called (tests, diagnose).
/// </summary>
internal static class Log
{
    private const int KeepFiles = 7;
    private static readonly Lock Gate = new();
    private static string? _dir;
    private static string? _currentDay;
    private static StreamWriter? _writer;

    public static string? Directory => _dir;

    public static void Initialize(string dir)
    {
        lock (Gate)
        {
            _dir = dir;
            System.IO.Directory.CreateDirectory(dir);
            Prune();
        }
    }

    public static void Info(string message) => Write("INF", message, null);
    public static void Warn(string message, Exception? ex = null) => Write("WRN", message, ex);
    public static void Error(string message, Exception? ex = null) => Write("ERR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        if (_dir is null) return;
        var now = DateTime.Now;
        var sb = new StringBuilder(128);
        sb.Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
          .Append(' ').Append(level).Append(' ').Append(message);
        if (ex is not null) sb.Append(" | ").Append(ex.GetType().Name).Append(": ").Append(ex.Message);
        lock (Gate)
        {
            try
            {
                var day = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                if (_writer is null || day != _currentDay)
                {
                    _writer?.Dispose();
                    _currentDay = day;
                    var path = Path.Combine(_dir, $"agent-{day}.log");
                    _writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8) { AutoFlush = true };
                    Prune();
                }
                _writer.WriteLine(sb.ToString());
            }
            catch (IOException)
            {
                // logging must never take the agent down
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static void Prune()
    {
        if (_dir is null) return;
        try
        {
            var files = new DirectoryInfo(_dir).GetFiles("agent-*.log")
                .OrderByDescending(f => f.Name, StringComparer.Ordinal)
                .Skip(KeepFiles);
            foreach (var f in files) f.Delete();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static void Shutdown()
    {
        lock (Gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }
}

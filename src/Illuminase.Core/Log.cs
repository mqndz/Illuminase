using System.Diagnostics;
using System.Text;

namespace Illuminase.Core;

public enum LogLevel { Debug, Info, Warn, Error }

/// <summary>
/// Deliberately tiny rolling file logger. A logging framework would be a dependency, a
/// configuration surface and a startup cost for something that only needs to append lines
/// to a file that nobody reads unless something has gone wrong.
///
/// Writes are queued and flushed on a background thread so no caller ever blocks on disk,
/// which matters because the audio and render paths both log on failure.
/// </summary>
public static class Log
{
    private const long MaxBytes = 2 * 1024 * 1024;
    private const int KeepFiles = 3;

    private static readonly BlockingCollectionShim Queue = new();
    private static readonly object FileLock = new();
    private static string? _path;
    private static bool _started;

    public static LogLevel MinimumLevel { get; set; } = LogLevel.Info;

    public static void Start()
    {
        if (_started) return;
        _started = true;

        try
        {
            IlluminasePaths.EnsureCreated();
            _path = Path.Combine(IlluminasePaths.LogsDirectory, "illuminase.log");
            Roll();
        }
        catch
        {
            // If we cannot even open a log file there is nowhere useful to report it.
            // Logging degrades to debug output rather than taking the app down.
            _path = null;
        }

        var thread = new Thread(PumpLoop)
        {
            IsBackground = true,
            Name = "Illuminase.Log",
            Priority = ThreadPriority.BelowNormal,
        };
        thread.Start();
    }

    public static void Debug(string message) => Write(LogLevel.Debug, message, null);
    public static void Info(string message) => Write(LogLevel.Info, message, null);
    public static void Warn(string message, Exception? ex = null) => Write(LogLevel.Warn, message, ex);
    public static void Error(string message, Exception? ex = null) => Write(LogLevel.Error, message, ex);

    private static void Write(LogLevel level, string message, Exception? ex)
    {
        if (level < MinimumLevel) return;

        var sb = new StringBuilder(160);
        sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
          .Append(" [").Append(level.ToString().ToUpperInvariant().PadRight(5)).Append("] ")
          .Append(message);

        if (ex is not null)
        {
            sb.AppendLine().Append("    ").Append(ex.GetType().Name).Append(": ").Append(ex.Message);
            if (ex.StackTrace is { Length: > 0 } st)
                sb.AppendLine().Append(st);
        }

        var line = sb.ToString();
        Trace.WriteLine(line);
        Queue.Add(line);
    }

    private static void PumpLoop()
    {
        foreach (var line in Queue.Consume())
        {
            if (_path is null) continue;
            try
            {
                lock (FileLock)
                {
                    File.AppendAllText(_path, line + Environment.NewLine);
                    if (new FileInfo(_path).Length > MaxBytes) Roll();
                }
            }
            catch
            {
                // Disk full, file locked, profile roaming - none of these are worth
                // crashing an ambient lighting utility over.
            }
        }
    }

    private static void Roll()
    {
        if (_path is null) return;

        var oldest = _path + "." + KeepFiles;
        if (File.Exists(oldest)) File.Delete(oldest);

        for (var i = KeepFiles - 1; i >= 1; i--)
        {
            var from = _path + "." + i;
            if (File.Exists(from)) File.Move(from, _path + "." + (i + 1), overwrite: true);
        }

        if (File.Exists(_path)) File.Move(_path, _path + ".1", overwrite: true);
    }

    /// <summary>
    /// Minimal unbounded producer/consumer queue. Avoids pulling in System.Threading.Channels
    /// semantics we do not need, and never blocks the producer.
    /// </summary>
    private sealed class BlockingCollectionShim
    {
        private readonly Queue<string> _items = new();
        private readonly object _gate = new();

        public void Add(string item)
        {
            lock (_gate)
            {
                // Bound the queue so a logging storm cannot grow memory without limit.
                if (_items.Count > 4096) _items.Dequeue();
                _items.Enqueue(item);
                Monitor.Pulse(_gate);
            }
        }

        public IEnumerable<string> Consume()
        {
            while (true)
            {
                string item;
                lock (_gate)
                {
                    while (_items.Count == 0) Monitor.Wait(_gate);
                    item = _items.Dequeue();
                }
                yield return item;
            }
        }
    }
}

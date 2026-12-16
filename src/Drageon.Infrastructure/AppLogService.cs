using System.Collections.Concurrent;
using System.Text;
using Drageon.Core;

namespace Drageon.Infrastructure;

public sealed class AppLogService(IPortablePathService paths, ISettingsService? settings = null) : IAppLogService, IDisposable
{
    private const int Capacity = 1000;
    private readonly ConcurrentQueue<LogEntry> _entries = new();
    private readonly object _fileLock = new();
    private readonly Dictionary<string, StringBuilder> _buffers = new(StringComparer.OrdinalIgnoreCase);
    private Timer? _timer;
    private int _lines;
    private int _characters;
    private bool _disposed;
    private readonly string _filePath = paths.Resolve("app", "var", "logs", "app", "runtime.log");

    public event EventHandler<LogEntry>? EntryAdded;

    public IReadOnlyList<LogEntry> GetRecent(int maximum = 1000) =>
        _entries.TakeLast(Math.Max(1, maximum)).ToArray();

    public void Write(string component, string message, LogSeverity severity = LogSeverity.Information)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var entry = new LogEntry(DateTimeOffset.Now, component, message.TrimEnd(), severity);
        _entries.Enqueue(entry);
        while (_entries.Count > Capacity) _entries.TryDequeue(out _);

        Append(_filePath, Format(entry), severity == LogSeverity.Error);
        EntryAdded?.Invoke(this, entry);
    }

    internal void Append(string path, string line, bool urgent = false)
    {
        lock (_fileLock)
        {
            if (!_buffers.TryGetValue(path, out var buffer)) _buffers[path] = buffer = new();
            buffer.AppendLine(line);
            _characters += line.Length;
            if (++_lines >= 100 || _characters >= 65536 || urgent || _disposed) Flush();
            else if (_lines == 1)
            {
                _timer ??= new Timer(_ => Flush());
                _timer.Change(250, Timeout.Infinite);
            }
        }
    }

    public void Flush()
    {
        lock (_fileLock)
        {
            foreach (var (path, buffer) in _buffers)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    var text = buffer.ToString();
                    var config = settings?.Current;
                    var limit = Math.Clamp(config?.LogSizeMiB ?? 5, 1, 1024) * 1048576L;
                    var file = new FileInfo(path);
                    if (file.Exists && file.Length > 0 && file.Length + Encoding.UTF8.GetByteCount(text) > limit)
                        Rotate(path, Math.Clamp(config?.LogFileCount ?? 3, 1, 10));
                    File.AppendAllText(path, text, path == _filePath ? Encoding.UTF8 : new UTF8Encoding(false));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A locked log must not interrupt server output.
                }
            }
            _buffers.Clear();
            _lines = _characters = 0;
        }
    }

    private static void Rotate(string path, int count)
    {
        // Count includes the active log. Only touch this writer's numbered archives.
        for (int i = 9; i >= count; i--) File.Delete($"{path}.{i}");
        if (count == 1) { File.Delete(path); return; }
        for (int i = count - 1; i > 0; i--)
        {
            var source = i == 1 ? path : $"{path}.{i - 1}";
            if (File.Exists(source)) File.Move(source, $"{path}.{i}", true);
        }
    }

    public void Dispose()
    {
        lock (_fileLock)
        {
            _disposed = true;
            _timer?.Dispose();
            Flush();
        }
    }

    public void Clear()
    {
        _entries.Clear();
        try
        {
            lock (_fileLock)
            {
                _buffers.Remove(_filePath);
                Flush();
                File.WriteAllText(_filePath, string.Empty);
            }
        }
        catch (IOException)
        {
        }
    }

    private static string Format(LogEntry entry) =>
        $"[{entry.Timestamp:dd.MM HH:mm:ss}] [{entry.Component}] [{entry.Severity}] {entry.Message}";
}

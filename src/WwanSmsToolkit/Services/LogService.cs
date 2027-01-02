using System.Text;

namespace WwanSmsToolkit.Services;

public class LogService
{
    public const int MaxBufferedLines = 1500;
    public const int MaxBufferedChars = 220_000;

    private readonly object _lock = new();
    private readonly Queue<string> _lines = new(MaxBufferedLines);
    private int _totalChars;
    private long _version;

    public bool DebugEnabled { get; set; }
    public long Version { get { lock (_lock) return _version; } }
    public event Action<string>? LogAdded;

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message) => Write("ERR ", message);
    public void Debug(string message)
    {
        if (DebugEnabled) Write("DBG ", message);
    }

    private void Write(string level, string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {message}";
        int lineCost = line.Length + Environment.NewLine.Length;
        lock (_lock)
        {
            _lines.Enqueue(line);
            _totalChars += lineCost;
            while (_lines.Count > MaxBufferedLines || (_totalChars > MaxBufferedChars && _lines.Count > 1))
            {
                string removed = _lines.Dequeue();
                _totalChars -= removed.Length + Environment.NewLine.Length;
            }
            _version++;
        }
        LogAdded?.Invoke(line);
    }

    public string GetFullLog()
    {
        lock (_lock)
        {
            if (_lines.Count == 0) return string.Empty;
            var sb = new StringBuilder(Math.Max(256, _totalChars));
            foreach (var line in _lines)
                sb.AppendLine(line);
            return sb.ToString();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _lines.Clear();
            _totalChars = 0;
            _version++;
        }
    }
}

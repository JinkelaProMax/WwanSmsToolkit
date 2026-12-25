using System.Text;

namespace WwanSmsToolkit.Services;

public class LogService
{
    private readonly object _lock = new();
    private readonly StringBuilder _buffer = new();

    public bool DebugEnabled { get; set; }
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
        lock (_lock)
        {
            _buffer.AppendLine(line);
            if (_buffer.Length > 200_000)
                _buffer.Remove(0, 50_000);
        }
        LogAdded?.Invoke(line);
    }

    public string GetFullLog()
    {
        lock (_lock) return _buffer.ToString();
    }

    public void Clear()
    {
        lock (_lock) _buffer.Clear();
    }
}

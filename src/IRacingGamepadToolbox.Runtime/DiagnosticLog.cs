using System.Collections.Concurrent;
using System.Text;

namespace IRacingGamepadToolbox.Runtime;

public sealed record DiagnosticEntry(DateTimeOffset TimestampLocal, string Level, string Category, string Message)
{
    public string Formatted => $"[{TimestampLocal:HH:mm:ss.fff}] [{Level}] [{Category}] {Message}";
}

/// <summary>
/// Thread-safe bounded diagnostic ring buffer supporting live UI viewing and one-click file export.
/// </summary>
public sealed class DiagnosticLog
{
    private readonly ConcurrentQueue<DiagnosticEntry> _entries = new();
    private readonly int _maxEntries;

    public DiagnosticLog(int maxEntries = 600)
    {
        _maxEntries = Math.Max(50, maxEntries);
    }

    public void Info(string category, string message) => Append("INFO", category, message);
    public void Warn(string category, string message) => Append("WARN", category, message);
    public void Error(string category, string message) => Append("ERR ", category, message);

    public void Append(string level, string category, string message)
    {
        _entries.Enqueue(new DiagnosticEntry(DateTimeOffset.Now, level, category, message));
        while (_entries.Count > _maxEntries && _entries.TryDequeue(out _))
        {
        }
    }

    public IReadOnlyList<DiagnosticEntry> Snapshot() => _entries.ToArray();

    public string ExportText()
    {
        var sb = new StringBuilder();
        foreach (var entry in _entries)
            sb.AppendLine(entry.Formatted);
        return sb.ToString();
    }

    public void ExportToFile(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, ExportText(), Encoding.UTF8);
    }
}

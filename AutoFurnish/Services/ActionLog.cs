using System;
using System.Collections.Generic;

namespace AutoFurnish.Services;

public enum LogLevel { Info, Action, Warning, Error }

public sealed record LogEntry(DateTime Time, LogLevel Level, string Message);

/// <summary>In-memory log of every action and error, shown in the log window and mirrored to /xllog.</summary>
public sealed class ActionLog
{
    private const int MaxEntries = 2000;
    private readonly List<LogEntry> entries = new();
    private readonly object gate = new();

    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (gate) return entries.ToArray();
    }

    public void Clear()
    {
        lock (gate) entries.Clear();
    }

    public void Info(string msg) => Add(LogLevel.Info, msg);
    public void Action(string msg) => Add(LogLevel.Action, msg);
    public void Warning(string msg) => Add(LogLevel.Warning, msg);
    public void Error(string msg, Exception? ex = null) => Add(LogLevel.Error, ex == null ? msg : $"{msg}: {ex.Message}", ex);

    private void Add(LogLevel level, string msg, Exception? ex = null)
    {
        lock (gate)
        {
            entries.Add(new LogEntry(DateTime.Now, level, msg));
            if (entries.Count > MaxEntries) entries.RemoveRange(0, entries.Count - MaxEntries);
        }

        switch (level)
        {
            case LogLevel.Error: Plugin.Log.Error(ex, msg); break;
            case LogLevel.Warning: Plugin.Log.Warning(msg); break;
            default: Plugin.Log.Information(msg); break;
        }
    }
}

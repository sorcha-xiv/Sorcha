using System.Globalization;
using Dalamud.Plugin.Services;
using Serilog;
using Serilog.Events;
using Serilog.Parsing;

namespace Sorcha;

// Sorcha's log, which also keeps its latest lines in memory for a problem report (SorchaWindow.ProblemReport.cs). Warnings
// and errors are kept apart from the steps, so a long session's steps never push out what went wrong. An exception is kept
// by its type alone, since its message can hold a path.
internal sealed class RecentLog(IPluginLog log) : IPluginLog
{
    private const int MaxSteps = 60;
    private const int MaxProblems = 25;

    private sealed record Line(DateTime At, string Template, object[] Values, string? Error);

    private readonly Queue<Line> steps = new();
    private readonly Queue<Line> problems = new();

    public ILogger Logger => log.Logger;

    public LogEventLevel MinimumLogLevel
    {
        get => log.MinimumLogLevel;
        set => log.MinimumLogLevel = value;
    }

    public string[] Steps() => Read(steps);

    public string[] Problems() => Read(problems);

    // For lines that measure Sorcha rather than say what it did (FrameAudit).
    public void WriteUnkept(string line) => log.Information("{Line}", line);

    public void Write(LogEventLevel level, Exception? exception, string messageTemplate, params object[] values)
    {
        if (level >= LogEventLevel.Information)
            Keep(level >= LogEventLevel.Warning ? problems : steps, level >= LogEventLevel.Warning ? MaxProblems : MaxSteps,
                new(DateTime.UtcNow, messageTemplate, values, exception?.GetType().Name));
        log.Write(level, exception, messageTemplate, values);
    }

    public void Fatal(string messageTemplate, params object[] values) => Write(LogEventLevel.Fatal, null, messageTemplate, values);
    public void Fatal(Exception? exception, string messageTemplate, params object[] values) => Write(LogEventLevel.Fatal, exception, messageTemplate, values);
    public void Error(string messageTemplate, params object[] values) => Write(LogEventLevel.Error, null, messageTemplate, values);
    public void Error(Exception? exception, string messageTemplate, params object[] values) => Write(LogEventLevel.Error, exception, messageTemplate, values);
    public void Warning(string messageTemplate, params object[] values) => Write(LogEventLevel.Warning, null, messageTemplate, values);
    public void Warning(Exception? exception, string messageTemplate, params object[] values) => Write(LogEventLevel.Warning, exception, messageTemplate, values);
    public void Information(string messageTemplate, params object[] values) => Write(LogEventLevel.Information, null, messageTemplate, values);
    public void Information(Exception? exception, string messageTemplate, params object[] values) => Write(LogEventLevel.Information, exception, messageTemplate, values);
    public void Info(string messageTemplate, params object[] values) => Write(LogEventLevel.Information, null, messageTemplate, values);
    public void Info(Exception? exception, string messageTemplate, params object[] values) => Write(LogEventLevel.Information, exception, messageTemplate, values);
    public void Debug(string messageTemplate, params object[] values) => Write(LogEventLevel.Debug, null, messageTemplate, values);
    public void Debug(Exception? exception, string messageTemplate, params object[] values) => Write(LogEventLevel.Debug, exception, messageTemplate, values);
    public void Verbose(string messageTemplate, params object[] values) => Write(LogEventLevel.Verbose, null, messageTemplate, values);
    public void Verbose(Exception? exception, string messageTemplate, params object[] values) => Write(LogEventLevel.Verbose, exception, messageTemplate, values);

    // Background work logs too, so both queues are read and written under a lock.
    private static void Keep(Queue<Line> lines, int limit, Line line)
    {
        lock (lines)
        {
            lines.Enqueue(line);
            while (lines.Count > limit)
                lines.Dequeue();
        }
    }

    // Lines are put into words only here, so logging costs no formatting of its own.
    private string[] Read(Queue<Line> lines)
    {
        Line[] kept;
        lock (lines)
            kept = [.. lines];
        return [.. kept.Select(line => string.Create(CultureInfo.InvariantCulture, $"{line.At:HH:mm:ss} {Text(line)}{(line.Error is { } error ? $" ({error})" : string.Empty)}"))];
    }

    // As the log file shows it: a text value without the quotes Serilog's own Render puts around it.
    private string Text(Line line)
    {
        if (!Logger.BindMessageTemplate(line.Template, line.Values, out var template, out var bound))
            return line.Template;
        var values = bound.ToDictionary(property => property.Name, property => property.Value);
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        foreach (var token in template.Tokens)
        {
            if (token is PropertyToken property && values.GetValueOrDefault(property.PropertyName) is ScalarValue { Value: string value })
                text.Write(value);
            else
                token.Render(values, text, CultureInfo.InvariantCulture);
        }
        return text.ToString();
    }
}

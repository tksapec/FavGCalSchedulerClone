using System.Globalization;
using System.Text;

namespace FavGCalSchedulerClone.App.Services;

public sealed class FileAppLogger : IAppLogger
{
    private const int RetentionDays = 30;
    private const int MaximumFileBytes = 5 * 1024 * 1024;
    private const int MaximumDailyFiles = 5;
    private readonly string _logDirectory;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _syncRoot = new();

    public FileAppLogger()
        : this(null, null)
    {
    }

    public FileAppLogger(string? logDirectory = null, Func<DateTimeOffset>? clock = null)
    {
        _logDirectory = string.IsNullOrWhiteSpace(logDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FavGCalSchedulerClone",
                "logs")
            : logDirectory;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public void LogError(Exception exception, string context)
    {
        var now = _clock();
        var builder = new StringBuilder()
            .Append('[')
            .Append(now.ToString("O", CultureInfo.InvariantCulture))
            .Append("] ERROR ")
            .AppendLine(Sanitize(context))
            .Append(exception.GetType().FullName)
            .AppendLine();

        Write(now, builder.ToString());
    }

    public void LogInfo(string message)
    {
        var now = _clock();
        Write(
            now,
            $"[{now.ToString("O", CultureInfo.InvariantCulture)}] INFO {Sanitize(message)}{Environment.NewLine}");
    }

    private void Write(DateTimeOffset now, string text)
    {
        try
        {
            lock (_syncRoot)
            {
                Directory.CreateDirectory(_logDirectory);
                DeleteExpiredLogs(now);
                var bytes = Encoding.UTF8.GetBytes(text);
                if (bytes.Length > MaximumFileBytes) return;
                for (var index = 0; index < MaximumDailyFiles; index++)
                {
                    var path = GetLogPath(now, index);
                    var currentLength = File.Exists(path) ? new FileInfo(path).Length : 0;
                    if (currentLength + bytes.Length > MaximumFileBytes) continue;
                    using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                    stream.Write(bytes);
                    return;
                }
            }
        }
        catch
        {
            // Logging must never crash the app.
        }
    }

    private string GetLogPath(DateTimeOffset now, int index)
    {
        return Path.Combine(_logDirectory, index == 0
            ? $"app-{now:yyyy-MM-dd}.log"
            : $"app-{now:yyyy-MM-dd}-{index}.log");
    }

    private void DeleteExpiredLogs(DateTimeOffset now)
    {
        var cutoff = now.Date.AddDays(-RetentionDays);
        foreach (var path in Directory.EnumerateFiles(_logDirectory, "app-*.log"))
        {
            var fileName = Path.GetFileNameWithoutExtension(path);
            if (fileName.Length < "app-yyyy-MM-dd".Length
                || (fileName.Length > "app-yyyy-MM-dd".Length
                    && (fileName["app-yyyy-MM-dd".Length] != '-'
                        || !int.TryParse(fileName[("app-yyyy-MM-dd".Length + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var suffix)
                        || suffix is < 1 or >= MaximumDailyFiles))
                || !DateTime.TryParseExact(
                    fileName["app-".Length.."app-yyyy-MM-dd".Length],
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var date)
                || date >= cutoff)
            {
                continue;
            }

            try
            {
                File.Delete(path);
            }
            catch
            {
                // Best-effort rotation.
            }
        }
    }

    private static string Sanitize(string value)
    {
        const int maximumLength = 16 * 1024;
        var sanitized = new string((value ?? string.Empty)
            .Where(character => !char.IsControl(character) || character is '\r' or '\n' or '\t')
            .Select(character => character is '\r' or '\n' or '\t' ? ' ' : character)
            .Take(maximumLength)
            .ToArray());
        return sanitized;
    }
}

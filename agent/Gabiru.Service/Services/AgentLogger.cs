namespace Gabiru.Service.Services;

public sealed class AgentLogger
{
    private readonly string? _logPath;
    private readonly object _sync = new();

    public AgentLogger(string? dataDir = null)
    {
        if (!string.IsNullOrWhiteSpace(dataDir))
        {
            Directory.CreateDirectory(dataDir);
            _logPath = Path.Combine(dataDir, "agent.log");
        }
    }

    public void Info(string message) => Write("INFO", message);

    public void Warn(string message) => Write("WARN", message);

    public void Error(string message, Exception? ex = null)
    {
        var full = ex is null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}";
        Write("ERROR", full);
    }

    private void Write(string level, string message)
    {
        var line = $"{DateTimeOffset.UtcNow:O} [{level}] {message}";
        lock (_sync)
        {
            Console.WriteLine(line);
            if (_logPath is not null)
            {
                try
                {
                    File.AppendAllText(_logPath, line + Environment.NewLine);
                }
                catch
                {
                    // Avoid crashing the service on log write errors.
                }
            }
        }
    }
}

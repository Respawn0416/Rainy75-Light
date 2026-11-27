using System.Diagnostics;
using System.IO;

namespace Rainy75.App;

internal sealed class ApplicationLog
{
    private readonly string _userDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Rainy75",
        "Logs");
    private readonly string _portableDirectory = Path.Combine(AppContext.BaseDirectory, "logs");
    private readonly string _fileName = $"rainy75-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log";

    public void Write(string message, Exception? error = null)
    {
        var entry = $"{DateTimeOffset.Now:O} {message}";
        if (error is not null)
        {
            entry += $"{Environment.NewLine}{error}";
        }

        if (!TryAppend(_userDirectory, entry) && !TryAppend(_portableDirectory, entry))
        {
            Trace.WriteLine(entry);
        }
    }

    private bool TryAppend(string directory, string entry)
    {
        try
        {
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, _fileName), entry + Environment.NewLine);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

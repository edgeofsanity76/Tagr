using System.Text;

namespace Tagr.App;

/// <summary>
/// Writes errors to %LocalAppData%\Tagr\log.txt so a failure leaves a trace instead of a blank window.
/// Set the environment variable TAGR_TRACE=1 to also log every exception as it is thrown (even ones Tagr handles),
/// which shows what a debugger would stop on during start-up.
/// </summary>
internal static class Diagnostics
{
    public static string LogPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tagr", "log.txt");

    private static readonly object Gate = new();

    public static void Start()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("Unhandled", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log("Unobserved task", e.Exception);
            e.SetObserved();
        };

        if (Environment.GetEnvironmentVariable("TAGR_TRACE") == "1")
        {
            Log("Trace on: logging every exception as it is thrown", null);
            AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
                Log("Thrown", e.Exception, firstChance: true);
        }
    }

    public static void Log(string what, Exception? ex, bool firstChance = false)
    {
        try
        {
            var text = new StringBuilder($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {what}");
            if (ex is not null)
            {
                text.Append($": {ex.GetType().FullName}: {ex.Message}");
                var stack = firstChance ? new System.Diagnostics.StackTrace(1, false).ToString() : ex.ToString();
                text.AppendLine().Append(string.Join(Environment.NewLine, stack.Split('\n').Take(firstChance ? 12 : 40).Select(l => "    " + l.TrimEnd())));
            }
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                File.AppendAllText(LogPath, text.AppendLine().ToString());
            }
        }
        catch (IOException)
        {
            // Logging must never take the app down.
        }
    }
}

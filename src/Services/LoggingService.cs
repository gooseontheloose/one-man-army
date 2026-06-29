using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace VRCGroupTools.Services;

public static class LoggingService
{
    private static readonly string LogFolder;
    private static readonly string CrashFolder;
    private static readonly string CurrentLogFile;
    private static readonly object _lock = new();
    private static StreamWriter? _logWriter;

    // ── Console window management ────────────────────────────────────────────
    [DllImport("kernel32.dll")] private static extern bool AllocConsole();
    [DllImport("kernel32.dll")] private static extern bool FreeConsole();
    [DllImport("kernel32.dll")] private static extern IntPtr GetConsoleWindow();
    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int nStdHandle);
    [DllImport("kernel32.dll")] private static extern bool GetConsoleMode(IntPtr h, out uint mode);
    [DllImport("kernel32.dll")] private static extern bool SetConsoleMode(IntPtr h, uint mode);
    [DllImport("user32.dll")]   private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private const int  STD_OUTPUT_HANDLE = -11;
    private const uint ENABLE_VT_PROCESSING = 0x0004;
    private const int  SW_HIDE = 0;
    private const int  SW_SHOW = 5;

    private static bool _consoleAllocated;
    private static IntPtr _consoleHwnd;

    // ── In-process event bus (UI can subscribe to live log entries) ───────────
    public record LogEntry(string Level, string Source, string Message, DateTime Timestamp);
    public static event Action<LogEntry>? EntryLogged;

    // ── State ─────────────────────────────────────────────────────────────────
    public static bool QuietMode  { get; set; } = true;
    public static bool DebugMode  { get; private set; } = false;

    static LoggingService()
    {
        var appDataPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VRCGroupTools");

        LogFolder   = Path.Combine(appDataPath, "Logs");
        CrashFolder = Path.Combine(appDataPath, "CrashReports");

        Directory.CreateDirectory(LogFolder);
        Directory.CreateDirectory(CrashFolder);

        var timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        CurrentLogFile = Path.Combine(LogFolder, $"log_{timestamp}.txt");

        CleanupOldFiles(LogFolder,   "log_*.txt",   10);
        CleanupOldFiles(CrashFolder, "crash_*.txt", 20);
    }

    public static void Initialize()
    {
        try
        {
            _logWriter = new StreamWriter(CurrentLogFile, append: true) { AutoFlush = true };

            // Log to file always (bypasses quiet mode filter)
            WriteToFile("INFO",  "App", $"VRC Inviter {App.Version} — session started");
            WriteToFile("DEBUG", "App", $"Log file: {CurrentLogFile}");
            WriteToFile("DEBUG", "App", $"OS: {Environment.OSVersion}  .NET: {Environment.Version}");
        }
        catch (Exception ex)
        {
            // Can't use LoggingService here since it failed — raw fallback
            System.Diagnostics.Debug.WriteLine($"[ERROR] Logging init failed: {ex.Message}");
        }
    }

    // ── Debug Mode (console window + verbose logs) ────────────────────────────
    public static void SetDebugMode(bool enabled)
    {
        DebugMode = enabled;
        QuietMode = !enabled;

        if (enabled)
        {
            EnsureConsole();
            if (_consoleHwnd != IntPtr.Zero)
                ShowWindow(_consoleHwnd, SW_SHOW);
            Log("SUCCESS", "DEBUG-MODE", "Debug mode ON — full diagnostic logging active");
        }
        else
        {
            Log("INFO", "DEBUG-MODE", "Debug mode OFF — switching to minimal log output");
            if (_consoleAllocated && _consoleHwnd != IntPtr.Zero)
                ShowWindow(_consoleHwnd, SW_HIDE);
        }
    }

    private static void EnsureConsole()
    {
        if (_consoleAllocated) return;

        AllocConsole();
        _consoleAllocated = true;
        _consoleHwnd = GetConsoleWindow();

        // Reconnect managed streams to the new native console
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
        Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });

        // Enable ANSI color codes
        var handle = GetStdHandle(STD_OUTPUT_HANDLE);
        if (GetConsoleMode(handle, out uint mode))
            SetConsoleMode(handle, mode | ENABLE_VT_PROCESSING);

        Console.Title = "VRC Inviter — Debug Console";
    }

    // ── ANSI color palette ────────────────────────────────────────────────────
    private const string Reset   = "\x1b[0m";
    private const string Cyan    = "\x1b[36m";
    private const string Yellow  = "\x1b[33m";
    private const string Red     = "\x1b[31m";
    private const string Green   = "\x1b[32m";
    private const string Magenta = "\x1b[35m";
    private const string Gray    = "\x1b[90m";

    private static string LevelColor(string level) => level switch
    {
        "INFO"    => Cyan,
        "WARN"    => Yellow,
        "ERROR"   => Red,
        "SUCCESS" => Green,
        "TRACE"   => Magenta,
        _         => Gray
    };

    // ── Core log method ───────────────────────────────────────────────────────
    public static void Log(string level, string source, string message,
        [CallerMemberName] string memberName = "",
        [CallerLineNumber] int lineNumber = 0)
    {
        // Fire in-process event for UI subscribers (always, before quiet-mode suppression)
        try { EntryLogged?.Invoke(new LogEntry(level, source, message, DateTime.Now)); } catch { }

        // Console output — suppressed in Quiet Mode for DEBUG and TRACE
        bool suppress = QuietMode && (level == "DEBUG" || level == "TRACE");
        if (!suppress && _consoleAllocated)
        {
            var color = LevelColor(level);
            Console.WriteLine($"{color}[{level}]{Reset} {Gray}[{source}]{Reset} {message}");
        }

        // File output — always write errors, rate limits, and session-start lines
        bool isRateLimit      = message.Contains("429") || message.Contains("Rate limited", StringComparison.OrdinalIgnoreCase);
        bool isAlwaysFile     = source == "App" || source == "CRASH" || level == "ERROR";
        if (isRateLimit || isAlwaysFile)
            WriteToFile(level, source, message);
    }

    private static void WriteToFile(string level, string source, string message)
    {
        var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
        var line = $"[{timestamp}] [{level}] [{source}] {message}";
        lock (_lock)
        {
            try { _logWriter?.WriteLine(line); }
            catch { }
        }
    }

    // ── Convenience shortcuts ─────────────────────────────────────────────────
    public static void Info(string source, string message)    => Log("INFO",    source, message);
    public static void Debug(string source, string message)   => Log("DEBUG",   source, message);
    public static void Warn(string source, string message)    => Log("WARN",    source, message);
    public static void Error(string source, string message)   => Log("ERROR",   source, message);
    public static void Success(string source, string message) => Log("SUCCESS", source, message);
    public static void Trace(string source, string message)   => Log("TRACE",   source, message);

    public static void Error(string source, Exception ex, string context = "")
    {
        var message = string.IsNullOrEmpty(context)
            ? $"{ex.GetType().Name}: {ex.Message}"
            : $"{context} — {ex.GetType().Name}: {ex.Message}";

        Log("ERROR", source, message);
        Log("ERROR", source, $"Stack: {ex.StackTrace}");
        if (ex.InnerException != null)
            Log("ERROR", source, $"Inner: {ex.InnerException.Message}");
    }

    // ── Crash report ──────────────────────────────────────────────────────────
    public static string WriteCrashReport(Exception ex, string context = "")
    {
        var timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        var crashFile = Path.Combine(CrashFolder, $"crash_{timestamp}.txt");

        try
        {
            using var writer = new StreamWriter(crashFile);
            writer.WriteLine("========================================");
            writer.WriteLine("   VRC Inviter — Crash Report");
            writer.WriteLine("========================================");
            writer.WriteLine();
            writer.WriteLine($"Timestamp: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            writer.WriteLine($"App Version: {App.Version}");
            writer.WriteLine($"OS: {Environment.OSVersion}");
            writer.WriteLine($".NET Version: {Environment.Version}");
            writer.WriteLine();

            if (!string.IsNullOrEmpty(context))
            {
                writer.WriteLine($"Context: {context}");
                writer.WriteLine();
            }

            writer.WriteLine("========================================");
            writer.WriteLine("   Exception Details");
            writer.WriteLine("========================================");
            writer.WriteLine();
            WriteExceptionDetails(writer, ex, 0);

            writer.WriteLine();
            writer.WriteLine("========================================");
            writer.WriteLine("   Recent Log Entries");
            writer.WriteLine("========================================");
            writer.WriteLine();

            try
            {
                if (File.Exists(CurrentLogFile))
                {
                    var lines = File.ReadAllLines(CurrentLogFile);
                    var startIndex = Math.Max(0, lines.Length - 50);
                    for (int i = startIndex; i < lines.Length; i++)
                        writer.WriteLine(lines[i]);
                }
            }
            catch
            {
                writer.WriteLine("(Could not read recent logs)");
            }

            Log("ERROR", "CRASH", $"Crash report written to: {crashFile}");
            return crashFile;
        }
        catch (Exception writeEx)
        {
            System.Diagnostics.Debug.WriteLine($"[ERROR] Failed to write crash report: {writeEx.Message}");
            return string.Empty;
        }
    }

    private static void WriteExceptionDetails(StreamWriter writer, Exception ex, int depth)
    {
        var indent = new string(' ', depth * 2);
        writer.WriteLine($"{indent}Exception Type: {ex.GetType().FullName}");
        writer.WriteLine($"{indent}Message: {ex.Message}");
        writer.WriteLine($"{indent}Source: {ex.Source}");
        writer.WriteLine();
        writer.WriteLine($"{indent}Stack Trace:");

        if (!string.IsNullOrEmpty(ex.StackTrace))
        {
            foreach (var line in ex.StackTrace.Split('\n'))
                writer.WriteLine($"{indent}  {line.Trim()}");
        }
        else
        {
            writer.WriteLine($"{indent}  (No stack trace available)");
        }

        if (ex.InnerException != null)
        {
            writer.WriteLine();
            writer.WriteLine($"{indent}--- Inner Exception ---");
            WriteExceptionDetails(writer, ex.InnerException, depth + 1);
        }
    }

    // ── Housekeeping ──────────────────────────────────────────────────────────
    private static void CleanupOldFiles(string folder, string pattern, int keepCount)
    {
        try
        {
            var files = Directory.GetFiles(folder, pattern)
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.CreationTime)
                .Skip(keepCount)
                .ToList();

            foreach (var file in files)
            {
                try { file.Delete(); }
                catch { }
            }
        }
        catch { }
    }

    public static void Shutdown()
    {
        Log("INFO", "App", "Application shutting down");
        lock (_lock)
        {
            _logWriter?.Flush();
            _logWriter?.Dispose();
            _logWriter = null;
        }
        if (_consoleAllocated)
            FreeConsole();
    }

    public static string GetLogFolder()        => LogFolder;
    public static string GetCrashFolder()      => CrashFolder;
    public static string GetCurrentLogFile()   => CurrentLogFile;
}

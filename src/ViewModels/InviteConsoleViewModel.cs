using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VRCGroupTools.Services;

namespace VRCGroupTools.ViewModels;

public class InviteLogEntry
{
    public string Level     { get; init; } = "";
    public string Source    { get; init; } = "";
    public string Message   { get; init; } = "";
    public string Timestamp { get; init; } = "";

    // Colour hint consumed by the view's DataTriggers
    public string Kind { get; init; } = "info"; // success | fail | ratelimit | info
}

public partial class InviteConsoleViewModel : ObservableObject
{
    private static readonly HashSet<string> _inviteSources = ["INVITE-QUEUE", "INVITER-SVC"];
    private const int MaxEntries = 2000;

    [ObservableProperty] private int _sentCount;
    [ObservableProperty] private int _failedCount;
    [ObservableProperty] private int _rateLimitCount;
    [ObservableProperty] private int _totalCount;

    public ObservableCollection<InviteLogEntry> Entries { get; } = [];

    public InviteConsoleViewModel()
    {
        LoggingService.EntryLogged += OnEntry;
    }

    private void OnEntry(LoggingService.LogEntry e)
    {
        // Filter: only invite-relevant sources, or API entries about invites / rate-limits
        bool isInviteSource = _inviteSources.Contains(e.Source);
        bool isApiInvite    = e.Source == "API" &&
                              (e.Message.Contains("429", StringComparison.Ordinal) ||
                               e.Message.Contains("invite", StringComparison.OrdinalIgnoreCase) ||
                               e.Message.Contains("Invite", StringComparison.Ordinal));
        if (!isInviteSource && !isApiInvite) return;

        var kind = DetermineKind(e.Level, e.Message);

        var entry = new InviteLogEntry
        {
            Level     = e.Level,
            Source    = e.Source,
            Message   = e.Message,
            Timestamp = e.Timestamp.ToString("HH:mm:ss"),
            Kind      = kind
        };

        // Dispatch to UI thread — EntryLogged may fire from background threads
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (Entries.Count >= MaxEntries)
                Entries.RemoveAt(0);
            Entries.Add(entry);

            switch (kind)
            {
                case "success":   SentCount++;       break;
                case "fail":      FailedCount++;     break;
                case "ratelimit": RateLimitCount++;  break;
            }
            TotalCount = Entries.Count;
        });
    }

    private static string DetermineKind(string level, string message)
    {
        if (message.Contains("429") || message.Contains("Rate limited", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("rate limit", StringComparison.OrdinalIgnoreCase))
            return "ratelimit";
        if (level == "SUCCESS" || message.Contains("successfully", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("sent successfully", StringComparison.OrdinalIgnoreCase))
            return "success";
        if (level == "ERROR" || level == "WARN" ||
            message.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("error", StringComparison.OrdinalIgnoreCase))
            return "fail";
        return "info";
    }

    [RelayCommand]
    private void Clear()
    {
        Entries.Clear();
        SentCount = 0;
        FailedCount = 0;
        RateLimitCount = 0;
        TotalCount = 0;
    }
}

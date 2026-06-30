using System.Net.Http;

namespace VRCGroupTools.Services;

public enum CooldownLevel { None, Soft, Hard, Extended, Resumed }

/// <summary>
/// Per-account sliding-window rate limiter with a three-tier cooldown state machine.
///   None  →  (signal)  →  Soft (60 s)
///   Soft  →  (signal)  →  Hard (1 h) — triggers API probe on expiry
///   Hard expired + API still 429 → Extended (12 h)
///   Hard expired + API clear      → Resumed
///   Extended expired              → Resumed
/// </summary>
public sealed class AccountRateLimiter
{
    public const int  MaxInvitesPerHour  = 99;
    public const int  WarnThreshold      = 95;

    private static readonly TimeSpan Window           = TimeSpan.FromHours(1);
    private static readonly TimeSpan SoftDuration     = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan HardDuration     = TimeSpan.FromHours(1);
    private static readonly TimeSpan ExtendedDuration = TimeSpan.FromHours(12);

    private const string ProbeUrl = "https://api.vrchat.cloud/api/1/auth/user?apiKey=JlE5Jldo5Jibnk5O5hTx6XVqsJu4WJ26";

    // ── Per-account mutable state ─────────────────────────────────────────────
    private sealed class AccountState
    {
        public Queue<DateTime> Timestamps     { get; } = new();
        public int  ConsecutiveFailures       { get; set; }
        public CooldownLevel Level            { get; set; } = CooldownLevel.None;
        public DateTime? CooldownUntil        { get; set; }
        public bool HadSoftCooldown           { get; set; }
        public string? ResumedLabel           { get; set; } // "Cooldown Complete" or "Extended Cooldown Complete"
    }

    private readonly Dictionary<string, AccountState> _states
        = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    // ── Queries ───────────────────────────────────────────────────────────────

    public int GetHourCount(string id)
    {
        lock (_lock) { Prune(Get(id)); return Get(id).Timestamps.Count; }
    }

    public bool IsAtOrOverLimit(string id)
    {
        lock (_lock) { Prune(Get(id)); return Get(id).Timestamps.Count >= MaxInvitesPerHour; }
    }

    // True when the account is actively in a cooldown and must not send
    public bool IsBlocked(string id)
    {
        lock (_lock)
        {
            var s = Get(id);
            // Soft expires automatically on time
            if (s.Level == CooldownLevel.Soft && s.CooldownUntil.HasValue && DateTime.UtcNow >= s.CooldownUntil.Value)
            {
                s.Level = CooldownLevel.None;
                s.CooldownUntil = null;
            }
            return s.Level is CooldownLevel.Soft or CooldownLevel.Hard or CooldownLevel.Extended;
        }
    }

    public CooldownLevel GetLevel(string id)
    {
        lock (_lock) { return Get(id).Level; }
    }

    public TimeSpan GetRemaining(string id)
    {
        lock (_lock)
        {
            var s = Get(id);
            if (!s.CooldownUntil.HasValue) return TimeSpan.Zero;
            var r = s.CooldownUntil.Value - DateTime.UtcNow;
            return r > TimeSpan.Zero ? r : TimeSpan.Zero;
        }
    }

    // For UI summary: returns the worst active state across all tracked accounts
    public (CooldownLevel Worst, string? ResumedLabel) GetWorstState()
    {
        lock (_lock)
        {
            CooldownLevel worst = CooldownLevel.None;
            string? label = null;
            foreach (var s in _states.Values)
            {
                if ((int)s.Level > (int)worst)
                {
                    worst = s.Level;
                    label = s.ResumedLabel;
                }
            }
            return (worst, label);
        }
    }

    // Returns all account IDs currently tracked (for expiry checks)
    public IReadOnlyList<string> GetAllIds()
    {
        lock (_lock) { return [.. _states.Keys]; }
    }

    // ── Mutations ─────────────────────────────────────────────────────────────

    public void RecordSuccess(string id)
    {
        lock (_lock)
        {
            var s = Get(id);
            s.Timestamps.Enqueue(DateTime.UtcNow);
            Prune(s);
            s.ConsecutiveFailures = 0;
            if (s.Level == CooldownLevel.Resumed)
            {
                s.Level = CooldownLevel.None;
                s.ResumedLabel = null;
            }
        }
    }

    // Returns the CooldownLevel just entered (None = no escalation triggered)
    // isErrorFailure is kept for call-site compatibility but no longer drives escalation —
    // only a real 429 or hitting the hourly cap are authoritative rate-limit signals.
    public CooldownLevel RecordFailure(string id, bool isHttp429, bool isErrorFailure)
    {
        lock (_lock)
        {
            var s = Get(id);
            Prune(s);
            var count = s.Timestamps.Count;

            // Don't re-trigger while already in Hard / Extended
            if (s.Level is CooldownLevel.Hard or CooldownLevel.Extended)
                return CooldownLevel.None;

            s.ConsecutiveFailures++;

            // Only treat real VRChat rate-limit signals as escalation triggers.
            // Non-429 errors (already in group, already invited, user not found, etc.)
            // must never cause cooldown — they are not rate limits.
            bool signal = isHttp429 || count >= MaxInvitesPerHour;

            if (!signal) return CooldownLevel.None;

            // Escalate: Soft already seen → Hard
            if (s.Level == CooldownLevel.Soft || s.HadSoftCooldown)
            {
                s.Level = CooldownLevel.Hard;
                s.CooldownUntil = DateTime.UtcNow + HardDuration;
                s.ConsecutiveFailures = 0;
                return CooldownLevel.Hard;
            }

            // First signal → Soft
            s.Level = CooldownLevel.Soft;
            s.CooldownUntil = DateTime.UtcNow + SoftDuration;
            s.HadSoftCooldown = true;
            return CooldownLevel.Soft;
        }
    }

    // Check whether a Hard/Extended timer has elapsed; returns (justExpired, previousLevel)
    // Does NOT change state — caller handles probe + transition
    public (bool JustExpired, CooldownLevel Was) CheckExpiry(string id)
    {
        lock (_lock)
        {
            var s = Get(id);
            if (s.Level is not (CooldownLevel.Hard or CooldownLevel.Extended))
                return (false, s.Level);
            if (!s.CooldownUntil.HasValue || DateTime.UtcNow < s.CooldownUntil.Value)
                return (false, s.Level);
            return (true, s.Level);
        }
    }

    // Call after Hard expires and API confirms NOT rate limited anymore
    public void SetResumed(string id)
    {
        lock (_lock)
        {
            var s = Get(id);
            s.Level = CooldownLevel.Resumed;
            s.CooldownUntil = null;
            s.ConsecutiveFailures = 0;
            s.ResumedLabel = "Cooldown Complete";
        }
    }

    // Call after Hard expires but API still returns 429 → escalate to Extended
    public void SetExtended(string id)
    {
        lock (_lock)
        {
            var s = Get(id);
            s.Level = CooldownLevel.Extended;
            s.CooldownUntil = DateTime.UtcNow + ExtendedDuration;
            s.ConsecutiveFailures = 0;
        }
    }

    // Call after Extended expires
    public void SetExtendedResumed(string id)
    {
        lock (_lock)
        {
            var s = Get(id);
            s.Level = CooldownLevel.Resumed;
            s.CooldownUntil = null;
            s.ConsecutiveFailures = 0;
            s.HadSoftCooldown = false; // full reset after 12h
            s.ResumedLabel = "Extended Cooldown Complete";
        }
    }

    // ── API probe (uses the account's own HttpClient) ─────────────────────────

    /// <summary>
    /// Makes a lightweight GET to verify whether the account is still rate-limited.
    /// Returns true if VRChat returns 429 (still limited), false otherwise.
    /// </summary>
    public static async Task<bool> IsStillRateLimitedAsync(HttpClient? client)
    {
        if (client is null) return false;
        try
        {
            var resp = await client.GetAsync(ProbeUrl);
            return resp.StatusCode == System.Net.HttpStatusCode.TooManyRequests;
        }
        catch
        {
            return false; // network error — assume clear, resume
        }
    }

    // ── Private helpers ───────────────────────────────────────────────────────

    private AccountState Get(string id)
    {
        if (!_states.TryGetValue(id, out var s))
            _states[id] = s = new AccountState();
        return s;
    }

    private static void Prune(AccountState s)
    {
        var cutoff = DateTime.UtcNow - Window;
        while (s.Timestamps.Count > 0 && s.Timestamps.Peek() < cutoff)
            s.Timestamps.Dequeue();
    }
}

namespace VRCGroupTools.Services;

public interface IInviteSessionTracker
{
    event Action<string>? CurrentSessionCountChanged;

    int GetCurrentSessionCount(string groupId);
    void Increment(string groupId, int amount = 1);
    void Reset(string groupId);
}

public class InviteSessionTracker : IInviteSessionTracker
{
    private readonly object _lock = new();
    private readonly Dictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);

    public event Action<string>? CurrentSessionCountChanged;

    public int GetCurrentSessionCount(string groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId))
            return 0;

        lock (_lock)
        {
            return _counts.TryGetValue(groupId, out var count) ? count : 0;
        }
    }

    public void Increment(string groupId, int amount = 1)
    {
        if (string.IsNullOrWhiteSpace(groupId) || amount <= 0)
            return;

        lock (_lock)
        {
            _counts[groupId] = GetCurrentSessionCount(groupId) + amount;
        }

        CurrentSessionCountChanged?.Invoke(groupId);
    }

    public void Reset(string groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId))
            return;

        lock (_lock)
        {
            _counts.Remove(groupId);
        }

        CurrentSessionCountChanged?.Invoke(groupId);
    }
}

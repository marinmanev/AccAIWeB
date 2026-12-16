using System.Collections.Concurrent;

namespace AccAI.Web;

/// <summary>
/// Counts AI assistant messages per office per day, so one office can't run up the server's API bill.
/// Offices that use their own API key have no limit.
/// </summary>
public sealed class AssistantUsage(IConfiguration config, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<(int Office, DateOnly Day), int> _counts = new();

    public string? ServerKey => config["Assistant:ApiKey"] is { Length: > 0 } k ? k : null;
    public int DailyLimit => config.GetValue("Assistant:DailyMessagesPerOffice", 30);

    private DateOnly Today => DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);

    public int UsedToday(int officeId) => _counts.TryGetValue((officeId, Today), out var n) ? n : 0;

    public int LeftToday(int officeId) => Math.Max(0, DailyLimit - UsedToday(officeId));

    /// <summary>Takes one message from today's allowance. False when it is used up.</summary>
    public bool TryUse(int officeId)
    {
        (int Office, DateOnly Day) key = (officeId, Today);
        while (true)
        {
            var current = _counts.GetOrAdd(key, 0);
            if (current >= DailyLimit) return false;
            if (_counts.TryUpdate(key, current + 1, current))
            {
                foreach (var old in _counts.Keys.Where(k => k.Day < key.Day)) _counts.TryRemove(old, out _);
                return true;
            }
        }
    }
}

using System.Collections.Concurrent;

namespace AccAI.Web;

/// <summary>
/// Locks an e-mail address for a while after repeated wrong passwords, so a password can't be guessed
/// from many addresses at once. Kept in memory: a restart clears it, which is acceptable for one server.
/// </summary>
public sealed class LoginThrottle(TimeProvider clock)
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private sealed record Entry(int Failures, DateTimeOffset First);
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    private static string Key(string email) => email.Trim().ToLowerInvariant();

    public bool IsLocked(string email)
    {
        if (!_entries.TryGetValue(Key(email), out var e)) return false;
        if (clock.GetUtcNow() - e.First > Window) { _entries.TryRemove(Key(email), out _); return false; }
        return e.Failures >= MaxFailures;
    }

    public void Failed(string email)
    {
        var now = clock.GetUtcNow();
        _entries.AddOrUpdate(Key(email), _ => new Entry(1, now),
            (_, e) => now - e.First > Window ? new Entry(1, now) : e with { Failures = e.Failures + 1 });
        if (_entries.Count > 100_000) _entries.Clear(); // a flood of random addresses must not eat the memory
    }

    public void Succeeded(string email) => _entries.TryRemove(Key(email), out _);
}

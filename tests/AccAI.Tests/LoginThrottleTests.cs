using AccAI.Web;

namespace AccAI.Tests;

public class LoginThrottleTests
{
    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    [Fact]
    public void Locks_after_five_failures_and_normalizes_email()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-18T10:00:00Z"));
        var throttle = new LoginThrottle(clock);

        for (var i = 0; i < LoginThrottle.MaxFailures - 1; i++)
            throttle.Failed(" Person@Example.com ");

        Assert.False(throttle.IsLocked("person@example.com"));

        throttle.Failed("PERSON@example.com");
        Assert.True(throttle.IsLocked(" person@example.com "));
    }

    [Fact]
    public void Lock_expires_after_the_fifteen_minute_window()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-18T10:00:00Z"));
        var throttle = new LoginThrottle(clock);

        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
            throttle.Failed("person@example.com");

        Assert.True(throttle.IsLocked("person@example.com"));

        clock.Advance(LoginThrottle.Window + TimeSpan.FromSeconds(1));

        Assert.False(throttle.IsLocked("person@example.com"));
    }

    [Fact]
    public void Successful_login_clears_the_failure_counter()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-18T10:00:00Z"));
        var throttle = new LoginThrottle(clock);

        for (var i = 0; i < LoginThrottle.MaxFailures - 1; i++)
            throttle.Failed("person@example.com");

        throttle.Succeeded("PERSON@example.com");
        throttle.Failed("person@example.com");

        Assert.False(throttle.IsLocked("person@example.com"));
    }

    [Fact]
    public void Failure_window_restarts_after_expiry()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-18T10:00:00Z"));
        var throttle = new LoginThrottle(clock);

        for (var i = 0; i < LoginThrottle.MaxFailures - 1; i++)
            throttle.Failed("person@example.com");

        clock.Advance(LoginThrottle.Window + TimeSpan.FromSeconds(1));
        throttle.Failed("person@example.com");

        Assert.False(throttle.IsLocked("person@example.com"));
    }
}

using System.Threading.RateLimiting;

namespace MyBlog.Services.Recruitment;

public sealed class RecruitmentRunLimits : IDisposable
{
    private readonly ConcurrencyLimiter concurrency = new(new() { PermitLimit = 2, QueueLimit = 0 });
    private readonly FixedWindowRateLimiter rate = new(new()
    {
        PermitLimit = 8,
        Window = TimeSpan.FromMinutes(1),
        QueueLimit = 0
    });
    private int remaining;

    public RecruitmentRunLimits(IHostEnvironment environment, IConfiguration configuration)
    {
        remaining = Math.Clamp(configuration.GetValue<int?>("Recruitment:MaxRunsPerInstance")
            ?? (environment.IsDevelopment() ? 24 : 0), 0, 100);
    }

    public (int Remaining, bool Enabled) Capacity => (Math.Max(0, Volatile.Read(ref remaining)), Volatile.Read(ref remaining) > 0);

    public RunPermit Acquire()
    {
        var slot = concurrency.AttemptAcquire();
        if (slot.IsAcquired && Volatile.Read(ref remaining) > 0)
        {
            using var ratePermit = rate.AttemptAcquire();
            if (ratePermit.IsAcquired && Interlocked.Decrement(ref remaining) >= 0)
                return new(slot);
        }

        slot.Dispose();
        return new(null);
    }

    public void Dispose()
    {
        rate.Dispose();
        concurrency.Dispose();
    }

    public sealed class RunPermit(RateLimitLease? lease) : IDisposable
    {
        public bool Accepted => lease is not null;
        public void Dispose() => lease?.Dispose();
    }
}

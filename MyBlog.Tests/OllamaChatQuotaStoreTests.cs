using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MyBlog.Services;

namespace MyBlog.Tests;

/// <summary>
/// Logic-level coverage for the Ollama chat cost controls (in-memory fallback mode):
/// the one-concurrent-request lease, owner-mismatch-safe release, and the daily quota.
/// </summary>
public sealed class OllamaChatQuotaStoreTests
{
    [Fact]
    public async Task TryAcquire_WhileLeaseHeld_ReturnsServerBusy()
    {
        var store = CreateStore(dailyQuota: 10);

        var first = await store.TryAcquireAsync(CancellationToken.None);
        Assert.Equal(OllamaChatAccessResult.Success, first.Access);
        Assert.NotNull(first.LeaseOwnerId);

        var second = await store.TryAcquireAsync(CancellationToken.None);
        Assert.Equal(OllamaChatAccessResult.ServerBusy, second.Access);
        Assert.Null(second.LeaseOwnerId);

        await store.ReleaseLeaseAsync(first.LeaseOwnerId, CancellationToken.None);

        var third = await store.TryAcquireAsync(CancellationToken.None);
        Assert.Equal(OllamaChatAccessResult.Success, third.Access);
    }

    [Fact]
    public async Task ReleaseLease_WithWrongOwnerId_DoesNotFreeTheLease()
    {
        var store = CreateStore(dailyQuota: 10);

        var first = await store.TryAcquireAsync(CancellationToken.None);
        Assert.Equal(OllamaChatAccessResult.Success, first.Access);

        // A different request must not be able to release someone else's lease.
        await store.ReleaseLeaseAsync("some-other-owner", CancellationToken.None);
        await store.ReleaseLeaseAsync(null, CancellationToken.None);

        var blocked = await store.TryAcquireAsync(CancellationToken.None);
        Assert.Equal(OllamaChatAccessResult.ServerBusy, blocked.Access);

        await store.ReleaseLeaseAsync(first.LeaseOwnerId, CancellationToken.None);

        var afterRelease = await store.TryAcquireAsync(CancellationToken.None);
        Assert.Equal(OllamaChatAccessResult.Success, afterRelease.Access);
    }

    [Fact]
    public async Task TryAcquire_WhenDailyQuotaExhausted_ReturnsQuotaExceededAndReleasesLease()
    {
        var store = CreateStore(dailyQuota: 1);

        var first = await store.TryAcquireAsync(CancellationToken.None);
        Assert.Equal(OllamaChatAccessResult.Success, first.Access);

        // While the first request still holds the lease, a second attempt is rejected as "busy"
        // (the lease is checked before the quota, so a busy rejection never consumes quota).
        var busy = await store.TryAcquireAsync(CancellationToken.None);
        Assert.Equal(OllamaChatAccessResult.ServerBusy, busy.Access);

        // Once the first request finishes, quota is exhausted, so subsequent requests are rejected
        // for quota reasons rather than busy.
        await store.ReleaseLeaseAsync(first.LeaseOwnerId, CancellationToken.None);
        var quotaExceeded = await store.TryAcquireAsync(CancellationToken.None);
        Assert.Equal(OllamaChatAccessResult.QuotaExceeded, quotaExceeded.Access);
    }

    [Fact]
    public async Task TryAcquire_ConcurrentRequests_ExactlyOneSucceeds()
    {
        var store = CreateStore(dailyQuota: 100);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            store.TryAcquireAsync(CancellationToken.None)));

        Assert.Equal(1, results.Count(result => result.Access == OllamaChatAccessResult.Success));
        Assert.Equal(7, results.Count(result => result.Access == OllamaChatAccessResult.ServerBusy));
    }

    private static OllamaChatQuotaStore CreateStore(int dailyQuota)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OllamaChat:EnableOllamaChat"] = "true",
                ["OllamaChat:Endpoint"] = "https://ollama-stub.invalid",
                ["OllamaChat:DailyRequestQuota"] = dailyQuota.ToString(),
                ["OllamaChat:TimeoutSeconds"] = "600"
            })
            .Build();

        var settings = OllamaChatServiceSettings.FromConfiguration(configuration);
        // No FirestoreDb → the store uses its in-memory fallback.
        return new OllamaChatQuotaStore(settings, NullLogger<OllamaChatQuotaStore>.Instance, allowInMemory: true);
    }
}

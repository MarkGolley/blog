using Google.Api.Gax;
using Google.Cloud.Firestore;
using Microsoft.Extensions.Logging.Abstractions;
using MyBlog.Services;

namespace MyBlog.Tests;

public sealed class OllamaChatFirestoreTests
{
    private sealed class EmulatorFactAttribute : FactAttribute
    {
        public EmulatorFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FIRESTORE_EMULATOR_HOST")))
                Skip = "Requires a local Firestore emulator.";
        }
    }

    [EmulatorFact]
    public async Task IndependentClients_RespectOwnerDeadlineQuotaAndAtomicRollback()
    {
        var project = "demo-chat-" + Guid.NewGuid().ToString("N")[..16];
        FirestoreDb Client() => new FirestoreDbBuilder
            { ProjectId = project, EmulatorDetection = EmulatorDetection.EmulatorOnly }.Build();
        var db = Client();
        var lease = db.Document("ollamaChatLease/global");
        var first = Store(db, 600);
        var second = Store(Client(), 1);
        var token = CancellationToken.None;
        await db.Document("ollamaChatQuota/day-20000101").SetAsync(new { count = 999 });
        await lease.SetAsync(new { ownerId = "legacy-without-acquisition-time" });
        var legacy = await lease.GetSnapshotAsync();
        var recovery = OllamaChatQuotaStore.LegacyLeaseExpiry(legacy.UpdateTime!.Value.ToDateTimeOffset());
        Assert.InRange(recovery - legacy.ReadTime.ToDateTimeOffset(), TimeSpan.FromMinutes(64), TimeSpan.FromMinutes(65));
        Assert.Equal(OllamaChatAccessResult.ServerBusy, (await first.TryAcquireAsync(token)).Access);
        await lease.DeleteAsync();
        var contenders = await Task.WhenAll(first.TryAcquireAsync(token), second.TryAcquireAsync(token));
        var winner = Assert.Single(contenders, x => x.Access == OllamaChatAccessResult.Success);
        Assert.Single(contenders, x => x.Access == OllamaChatAccessResult.ServerBusy);
        var snapshot = await lease.GetSnapshotAsync();
        var day = snapshot.ReadTime.ToDateTime().ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        var quota = db.Document($"ollamaChatQuota/day-{day}");
        Assert.Equal(1L, (await quota.GetSnapshotAsync()).GetValue<long>("count"));

        // Simulate a long-running owner whose age exceeds the contender's timeout.
        await lease.UpdateAsync(new Dictionary<string, object> {
            ["acquiredAtUnixSeconds"] = DateTimeOffset.UtcNow.AddMinutes(-7).ToUnixTimeSeconds(),
            ["expiresAt"] = Timestamp.FromDateTime(DateTime.UtcNow.AddMinutes(3)) });
        Assert.Equal(OllamaChatAccessResult.ServerBusy, (await second.TryAcquireAsync(token)).Access);
        await lease.UpdateAsync("expiresAt", Timestamp.FromDateTime(DateTime.UtcNow.AddSeconds(-1)));
        var successor = await second.TryAcquireAsync(token);
        Assert.Equal(OllamaChatAccessResult.Success, successor.Access);
        await first.ReleaseLeaseAsync(winner.LeaseOwnerId, token);
        Assert.Equal(successor.LeaseOwnerId, (await lease.GetSnapshotAsync()).GetValue<string>("ownerId"));
        await second.ReleaseLeaseAsync(successor.LeaseOwnerId, token);
        Assert.Equal(OllamaChatAccessResult.QuotaExceeded, (await first.TryAcquireAsync(token)).Access);
        Assert.False((await lease.GetSnapshotAsync()).Exists);

        await quota.UpdateAsync("count", "invalid");
        Assert.Equal(OllamaChatAccessResult.StoreUnavailable, (await first.TryAcquireAsync(token)).Access);
        Assert.False((await lease.GetSnapshotAsync()).Exists);
    }

    private static OllamaChatQuotaStore Store(FirestoreDb db, int timeout) => new(
        new OllamaChatServiceSettings { TimeoutSeconds = timeout, DailyRequestQuota = 2 },
        NullLogger<OllamaChatQuotaStore>.Instance, db);
}

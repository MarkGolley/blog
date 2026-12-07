using System.Globalization;
using Google.Cloud.Firestore;

namespace MyBlog.Services;

/// <summary>
/// Outcome of attempting to reserve an inference slot (global concurrency lease + daily quota).
/// </summary>
public enum OllamaChatAccessResult
{
    Success,
    QuotaExceeded,
    ServerBusy,
    StoreUnavailable
}

/// <summary>
/// Enforces the Ollama chat cost controls:
/// 1. A global concurrency lease — at most one inference request across all website instances.
/// 2. A daily request quota — atomic check-and-increment, no refunds for failed requests.
///
/// Storage layout (Firestore, when available):
/// - Collection "ollamaChatQuota", document "day-yyyyMMdd" → { count }
/// - Collection "ollamaChatLease", document "global" → { ownerId, acquiredAtUnixSeconds, expiresAt }
///
/// The lease and the quota live in separate documents so neither operation can clobber the
/// other. When explicitly enabled for local development/tests an in-memory fallback
/// enforces the same rules for the current process.
/// </summary>
public sealed class OllamaChatQuotaStore
{
    private const string QuotaCollection = "ollamaChatQuota";
    private const string LeaseCollection = "ollamaChatLease";
    private const string GlobalLeaseDocument = "global";
    private const string OwnerField = "ownerId";
    private const string AcquiredAtField = "acquiredAtUnixSeconds";
    private const string CountField = "count";

    private readonly OllamaChatServiceSettings _settings;
    private readonly ILogger<OllamaChatQuotaStore> _logger;
    private readonly FirestoreDb? _db;

    // In-memory fallback state (used when Firestore is not configured).
    private readonly bool _allowInMemory;
    private readonly object _fallbackGate = new();
    private string? _fallbackLeaseOwner;
    private DateTimeOffset _fallbackLeaseAcquiredUtc;
    private string _fallbackQuotaDay = string.Empty;
    private int _fallbackQuotaCount;

    public OllamaChatQuotaStore(
        OllamaChatServiceSettings settings,
        ILogger<OllamaChatQuotaStore> logger,
        FirestoreDb? db = null, bool allowInMemory = false)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _db = db;
        _allowInMemory = allowInMemory;
    }

    /// <summary>
    /// Reserves an inference slot: first the global concurrency lease, then the daily quota.
    /// The lease is acquired first so a "server busy" rejection never consumes quota.
    /// On success the caller owns the returned lease id and must call
    /// <see cref="ReleaseLeaseAsync"/> (normally in a finally block).
    /// </summary>
    public async Task<(OllamaChatAccessResult Access, string? LeaseOwnerId)> TryAcquireAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var leaseOwnerId = Guid.NewGuid().ToString("N");

        if (_db is null)
        {
            if (!_allowInMemory) return (OllamaChatAccessResult.StoreUnavailable, null);
            return ReserveInMemory(leaseOwnerId);
        }

        var lease = _db.Collection(LeaseCollection).Document(GlobalLeaseDocument);
        try
        {
            var access = await _db.RunTransactionAsync(async tx =>
            {
                var snapshot = await tx.GetSnapshotAsync(lease, cancellationToken);
                var now = snapshot.ReadTime.ToDateTimeOffset();
                if (snapshot.Exists && now < LeaseExpiry(snapshot))
                    return OllamaChatAccessResult.ServerBusy;

                var day = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                var quota = _db.Collection(QuotaCollection).Document($"day-{day}");
                var daily = await tx.GetSnapshotAsync(quota, cancellationToken);
                long count = daily.Exists ? daily.GetValue<long>(CountField) : 0;
                if (count < 0) throw new InvalidDataException("Negative Ollama quota count.");
                if (count >= _settings.DailyRequestQuota) return OllamaChatAccessResult.QuotaExceeded;

                tx.Set(quota, new Dictionary<string, object> { [CountField] = count + 1 }, SetOptions.MergeAll);
                tx.Set(lease, new Dictionary<string, object>
                {
                    [OwnerField] = leaseOwnerId,
                    [AcquiredAtField] = now.ToUnixTimeSeconds(),
                    ["expiresAt"] = Timestamp.FromDateTimeOffset(now + LeaseStaleThreshold)
                });
                return OllamaChatAccessResult.Success;
            }, TransactionOptions.Default, cancellationToken);
            return (access, access == OllamaChatAccessResult.Success ? leaseOwnerId : null);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Ollama admission transaction failed.");
            return (OllamaChatAccessResult.StoreUnavailable, null);
        }
    }

    /// <summary>
    /// Releases the concurrency lease only if it is still owned by the given owner id, so one
    /// request can never release another request's lease (e.g. after takeover of a stale lease).
    /// </summary>
    public async Task ReleaseLeaseAsync(string? leaseOwnerId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(leaseOwnerId))
        {
            return;
        }

        if (_db == null)
        {
            ReleaseLeaseInMemory(leaseOwnerId);
            return;
        }

        try
        {
            var leaseRef = _db.Collection(LeaseCollection).Document(GlobalLeaseDocument);
            await _db.RunTransactionAsync(async transaction =>
            {
                var snapshot = await transaction.GetSnapshotAsync(leaseRef, cancellationToken).ConfigureAwait(false);
                if (snapshot.Exists &&
                    snapshot.TryGetValue<string>(OwnerField, out var owner) &&
                    string.Equals(owner, leaseOwnerId, StringComparison.Ordinal))
                {
                    transaction.Delete(leaseRef);
                }

                return 0;
            }, TransactionOptions.Default, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Never fail the request because lease cleanup failed; the staleness safety net
            // reclaims the lease after LeaseStaleThreshold.
            _logger.LogWarning(ex, "Failed to release Ollama chat concurrency lease.");
        }
    }

    /// <summary>
    /// A lease older than this is considered abandoned (crashed instance) and may be taken over.
    /// The end-to-end timeout bounds a legitimate hold, plus a buffer for clock/process skew.
    /// </summary>
    private TimeSpan LeaseStaleThreshold =>
        TimeSpan.FromSeconds(_settings.TimeoutSeconds) + TimeSpan.FromMinutes(5);

    private static DateTimeOffset LeaseExpiry(DocumentSnapshot snapshot)
    {
        if (snapshot.TryGetValue<Timestamp>("expiresAt", out var expiry))
            return expiry.ToDateTimeOffset();

        // Older documents have no owner-defined expiry. Use the server write time and
        // the maximum Cloud Run request duration plus a cleanup margin.
        return LegacyLeaseExpiry(snapshot.UpdateTime!.Value.ToDateTimeOffset());
    }

    internal static DateTimeOffset LegacyLeaseExpiry(DateTimeOffset lastWrite) => lastWrite.AddMinutes(65);

    private (OllamaChatAccessResult, string?) ReserveInMemory(string owner)
    {
        lock (_fallbackGate)
        {
            var now = DateTimeOffset.UtcNow;
            if (_fallbackLeaseOwner is not null && now - _fallbackLeaseAcquiredUtc < LeaseStaleThreshold)
                return (OllamaChatAccessResult.ServerBusy, null);

            var day = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            if (_fallbackQuotaDay != day)
            {
                _fallbackQuotaDay = day;
                _fallbackQuotaCount = 0;
            }
            if (_fallbackQuotaCount >= _settings.DailyRequestQuota)
                return (OllamaChatAccessResult.QuotaExceeded, null);

            _fallbackQuotaCount++;
            _fallbackLeaseOwner = owner;
            _fallbackLeaseAcquiredUtc = now;
            return (OllamaChatAccessResult.Success, owner);
        }
    }

    private void ReleaseLeaseInMemory(string leaseOwnerId)
    {
        lock (_fallbackGate)
        {
            if (string.Equals(_fallbackLeaseOwner, leaseOwnerId, StringComparison.Ordinal))
            {
                _fallbackLeaseOwner = null;
                _fallbackLeaseAcquiredUtc = default;
            }
        }
    }

}

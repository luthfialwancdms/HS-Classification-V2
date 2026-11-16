using Microsoft.Extensions.Configuration;

namespace HsClassifier.Infrastructure.Services;

/// <summary>
/// Daily cap on classifications for visitors who are not logged in, counted per browser id (the <c>X-Guest-Id</c> header,
/// a UUID the browser makes up). Limit: <c>Quota:GuestDailyClassifications</c>, default 5. The day follows the same fixed
/// UTC offset as <see cref="DailyQuotaService"/>. It also remembers which guest started which case, so one guest cannot
/// continue another guest's case.
/// ponytail: counts live in memory. A restart resets them, and a second server instance would count separately.
/// A visitor who clears browser data gets a new id, so this limits honest use only. Upgrade path: a guest_usage table,
/// or counting per IP once Nginx forwards the real client address.
/// </summary>
public class GuestQuotaService(IConfiguration config, TimeProvider clock)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (DateOnly Day, int Count)> _used = [];
    private readonly Dictionary<long, (string GuestId, DateOnly Day)> _owners = [];
    private DateOnly _swept;

    public int Limit => int.TryParse(config["Quota:GuestDailyClassifications"], out var n) && n > 0 ? n : 5;

    private TimeSpan Offset => TimeSpan.FromMinutes(
        int.TryParse(config["Quota:UtcOffsetMinutes"] ?? config["Ai:ReportUtcOffsetMinutes"], out var m) && m is >= -720 and <= 840 ? m : 420);

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime + Offset);

    private DateTimeOffset ResetAt() =>
        new(Today().AddDays(1).ToDateTime(TimeOnly.MinValue) - Offset, TimeSpan.Zero);

    /// <summary>Drops yesterday's entries; runs at most once per day so memory stays bounded.</summary>
    private void Sweep(DateOnly today)
    {
        if (_swept == today) return;
        foreach (var k in _used.Where(e => e.Value.Day != today).Select(e => e.Key).ToList()) _used.Remove(k);
        foreach (var k in _owners.Where(e => e.Value.Day != today).Select(e => e.Key).ToList()) _owners.Remove(k);
        _swept = today;
    }

    public QuotaStatus Get(string guestId)
    {
        lock (_gate)
        {
            var today = Today();
            var used = _used.TryGetValue(guestId, out var e) && e.Day == today ? e.Count : 0;
            return new(used < Limit, Limit, used, ResetAt());
        }
    }

    /// <summary>Counts one classification if the guest is under the limit. A refused try is not counted.</summary>
    public QuotaStatus TryConsume(string guestId)
    {
        lock (_gate)
        {
            var today = Today();
            Sweep(today);
            var used = _used.TryGetValue(guestId, out var e) && e.Day == today ? e.Count : 0;
            if (used >= Limit) return new(false, Limit, used, ResetAt());
            _used[guestId] = (today, used + 1);
            return new(true, Limit, used + 1, ResetAt());
        }
    }

    public void Own(long caseId, string guestId)
    {
        lock (_gate) _owners[caseId] = (guestId, Today());
    }

    public bool Owns(long caseId, string guestId)
    {
        lock (_gate) return _owners.TryGetValue(caseId, out var o) && o.GuestId == guestId && o.Day == Today();
    }
}

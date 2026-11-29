using System.Collections.Concurrent;

namespace Gac.Pms.Api;

/// <summary>إيقاف مؤقت للحساب بعد محاولات دخول خاطئة متتالية، إضافة إلى حد المحاولات لكل عنوان IP.</summary>
public static class LoginGuard
{
    private sealed record Entry(int Failures, DateTime First, DateTime? LockedUntil);
    private static readonly ConcurrentDictionary<string, Entry> Entries = new();
    public static int MaxFailures { get; set; } = 5;
    public static TimeSpan Window { get; set; } = TimeSpan.FromMinutes(15);

    public static void ThrowIfLocked(string email)
    {
        if (Entries.TryGetValue(email, out var e) && e.LockedUntil is DateTime until && until > DateTime.UtcNow)
            throw new ApiException(429, $"محاولات دخول خاطئة كثيرة لهذا الحساب. أعد المحاولة بعد {Math.Ceiling((until - DateTime.UtcNow).TotalMinutes)} دقيقة.");
    }

    public static void Failed(string email)
    {
        var now = DateTime.UtcNow;
        Entries.AddOrUpdate(email, _ => new Entry(1, now, null), (_, e) =>
        {
            if (now - e.First > Window) return new Entry(1, now, null);
            var n = e.Failures + 1;
            return new Entry(n, e.First, n >= MaxFailures ? now + Window : null);
        });
    }

    public static void Succeeded(string email) => Entries.TryRemove(email, out _);
}

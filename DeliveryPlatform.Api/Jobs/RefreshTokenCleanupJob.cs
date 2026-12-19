
using DeliveryPlatform.Data.Context;
using DeliveryPlatform.Service.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DeliveryPlatform.Api.Jobs;

public class RefreshTokenCleanupJob
{
    private readonly DeliveryPlatformDbContext _context;
    private readonly IClockService _clock;
    private readonly ILogger<RefreshTokenCleanupJob> _logger;

    public RefreshTokenCleanupJob(
        DeliveryPlatformDbContext context,
        IClockService clock,
        ILogger<RefreshTokenCleanupJob> logger)
    {
        _context = context;
        _clock = clock;
        _logger = logger;
    }

    public async Task ExecuteAsync()
    {
        // الحصول على الوقت الحالي باستخدام UTC
        var now = _clock.UtcNow;

        // تحديد التاريخ الذي يجب أن تكون عملية الإلغاء أقدم منه
        var revokedCutoff = now.AddDays(-7);

        // حذف التوكنات المنتهية أو الملغاة منذ أكثر من 7 أيام
        var deletedCount = await _context.RefreshTokens
            .Where(rt =>
                rt.ExpiresAtUtc <= now ||
                (rt.RevokedAtUtc.HasValue &&
                 rt.RevokedAtUtc.Value < revokedCutoff))
            .ExecuteDeleteAsync();
        /*
         HasValue: نتأكد أن التوكن ملغى فعلًا.
        AddDays(-7): نرجع 7 أيام من الوقت الحالي.
ExecuteDeleteAsync(): يحذف السجلات مباشرة من قاعدة البيانات دون تحميلها إلى الذاكرة.
         */

        // تسجيل عدد التوكنات التي تم حذفها
        _logger.LogInformation(
            "Refresh token cleanup completed. Deleted tokens: {Count}",
            deletedCount);
    }
}

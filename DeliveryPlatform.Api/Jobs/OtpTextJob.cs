using DeliveryPlatform.Data.Context;
using DeliveryPlatform.Service.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DeliveryPlatform.Api.Jobs;

public class OtpTextJob
{
    private readonly DeliveryPlatformDbContext _context;
    private readonly ISmsSender _smsSender;
    private readonly IClockService _clock;

    public OtpTextJob(
        DeliveryPlatformDbContext context,
        ISmsSender smsSender,
        IClockService clock)
    {
        _context = context;
        _smsSender = smsSender;
        _clock = clock;
    }

    public async Task SendAsync(int otpCodeId)
    {
        var otpCode = await _context.OtpCodes
            .AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == otpCodeId);

        if (otpCode == null
            || otpCode.IsUsed
            || otpCode.ExpiresAtUtc <= _clock.UtcNow)
        {
            return;
        }

        await _smsSender.SendAsync(
            otpCode.PhoneNumber,
            $"Your verification code is: {otpCode.Code}");
    }
}
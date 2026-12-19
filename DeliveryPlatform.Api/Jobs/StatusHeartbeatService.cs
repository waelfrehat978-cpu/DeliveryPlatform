
using DeliveryPlatform.Data.Context;
using DeliveryPlatform.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace DeliveryPlatform.Api.Jobs;

public class StatusHeartbeatService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<StatusHeartbeatService> _logger;

    public StatusHeartbeatService(
        IServiceScopeFactory scopeFactory,
        ILogger<StatusHeartbeatService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(
            TimeSpan.FromSeconds(60));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            using var scope = _scopeFactory.CreateScope();

            var context = scope.ServiceProvider
                .GetRequiredService<DeliveryPlatformDbContext>();

            var counts = await context.Orders
                .Where(o =>
                    o.Status == OrderStatus.Pending ||
                    o.Status == OrderStatus.Accepted ||
                    o.Status == OrderStatus.Preparing ||
                    o.Status == OrderStatus.OutForDelivery)
                .GroupBy(o => o.Status)
                .Select(g => new
                {
                    Status = g.Key,
                    Count = g.Count()
                })
                .ToListAsync(stoppingToken);

            var pending = counts
                .FirstOrDefault(x => x.Status == OrderStatus.Pending)?.Count ?? 0;

            var accepted = counts
                .FirstOrDefault(x => x.Status == OrderStatus.Accepted)?.Count ?? 0;

            var preparing = counts
                .FirstOrDefault(x => x.Status == OrderStatus.Preparing)?.Count ?? 0;

            var outForDelivery = counts
                .FirstOrDefault(x => x.Status == OrderStatus.OutForDelivery)?.Count ?? 0;

            _logger.LogInformation(
                "Order Status Heartbeat: Pending={Pending}, Accepted={Accepted}, Preparing={Preparing}, OutForDelivery={OutForDelivery}",
                pending,
                accepted,
                preparing,
                outForDelivery);
        }
    }
}
/*
 شو بعمل الكود؟
1. PeriodicTimer: ينتظر 60 ثانية بين كل تنفيذ.
2. IServiceScopeFactory: ينشئ Scope جديدًا حتى نستخدم DbContext المسجل كـ Scoped بشكل صحيح.
3. GroupBy: يجمع الطلبات حسب الحالة ويحسب عددها.
4. LogInformation: يطبع سطرًا واحدًا فيه أعداد الحالات الأربع.
5. stoppingToken: يسمح بإيقاف الخدمة بشكل سليم عند إغلاق التطبيق.
 */
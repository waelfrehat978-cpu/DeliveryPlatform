
using DeliveryPlatform.Service.Interfaces;
using Microsoft.Extensions.Logging;

namespace DeliveryPlatform.Api.Jobs;

public class DeclineAbandonedOrdersJob
{
    private readonly IOrderService _orderService;
    private readonly ILogger<DeclineAbandonedOrdersJob> _logger;

    public DeclineAbandonedOrdersJob(
        IOrderService orderService,
        ILogger<DeclineAbandonedOrdersJob> logger)
    {
        _orderService = orderService;
        _logger = logger;
    }

    // تنفيذ مهمة رفض الطلبات المعلقة القديمة
    public async Task ExecuteAsync()
    {
        // استدعاء منطق معالجة الطلبات الموجود داخل OrderService
        var declinedCount =
            await _orderService.DeclineAbandonedPendingOrdersAsync();

        // تسجيل عدد الطلبات التي تم رفضها
        _logger.LogInformation(
            "Abandoned orders job completed. Declined orders: {Count}",
            declinedCount);
    }
}
/*
 OrderService: يحتوي منطق العمل.



DeclineAbandonedOrdersJob: يشغّل المنطق ويسجل النتيجة.



Hangfire: يتولى جدولة المهمة وتشغيلها.
 */
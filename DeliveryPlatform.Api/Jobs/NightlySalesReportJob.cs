
using DeliveryPlatform.Data.Context;
using DeliveryPlatform.Data.Entities;
using DeliveryPlatform.Data.Enums;
using DeliveryPlatform.Service.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DeliveryPlatform.Api.Jobs;

public class NightlySalesReportJob
{
    private readonly DeliveryPlatformDbContext _context;
    private readonly ILogger<NightlySalesReportJob> _logger;

    public NightlySalesReportJob(
        DeliveryPlatformDbContext context,
        ILogger<NightlySalesReportJob> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task ExecuteAsync(DateTime reportDate)
    {
        // تحديد بداية ونهاية يوم التقرير بتوقيت UTC
        var startDate = reportDate.Date;
        var endDate = startDate.AddDays(1);

        // جلب جميع المتاجر
        var stores = await _context.Stores
            .AsNoTracking()
            .Select(s => s.Id)
            .ToListAsync();

        foreach (var storeId in stores)
        {
            // جلب الطلبات المكتملة للمتجر خلال يوم التقرير
            var orders = _context.Orders
                .Where(o =>
                    o.StoreId == storeId &&
                    o.Status == OrderStatus.Delivered &&
                    o.CreatedAtUtc >= startDate &&
                    o.CreatedAtUtc < endDate);

            // حساب عدد الطلبات وإجمالي الإيرادات
            var summary = await orders
                .GroupBy(o => o.StoreId)
                .Select(g => new
                {
                    OrderCount = g.Count(),
                    TotalRevenue = g.Sum(o => o.Total)
                })
                .FirstOrDefaultAsync();

            // البحث عن المنتج الأكثر مبيعًا حسب مجموع الكميات
            var topProduct = await (
                from orderLine in _context.OrderLines
                join order in _context.Orders
                    on orderLine.OrderId equals order.Id
                where order.StoreId == storeId
                    && order.Status == OrderStatus.Delivered
                    && order.CreatedAtUtc >= startDate
                    && order.CreatedAtUtc < endDate
                group orderLine by new
                {
                    orderLine.ProductId,
                    orderLine.ProductName
                }
                into productGroup
                orderby productGroup.Sum(x => x.Quantity) descending,
                        productGroup.Key.ProductId
                select new
                {
                    ProductId = productGroup.Key.ProductId,
                    ProductName = productGroup.Key.ProductName,
                    Quantity = productGroup.Sum(x => x.Quantity)
                }
            ).FirstOrDefaultAsync();

            // البحث عن تقرير سابق لنفس المتجر ونفس اليوم
            var report = await _context.DailyReports
                .FirstOrDefaultAsync(r =>
                    r.StoreId == storeId &&
                    r.ReportDateUtc == startDate);

            // إنشاء التقرير إذا لم يكن موجودًا
            if (report is null)
            {
                report = new DailyReport
                {
                    StoreId = storeId,
                    ReportDateUtc = startDate
                };

                _context.DailyReports.Add(report);
            }

            // تحديث بيانات التقرير
            report.OrderCount = summary?.OrderCount ?? 0;
            report.TotalRevenue = summary?.TotalRevenue ?? 0;
            report.TopSellingProductId = topProduct?.ProductId;
            report.TopSellingProductName = topProduct?.ProductName;
            report.TopSellingQuantity = topProduct?.Quantity ?? 0;
        }

        // حفظ تقارير جميع المتاجر
        await _context.SaveChangesAsync();

        // تسجيل نتيجة تنفيذ المهمة
        _logger.LogInformation(
            "Nightly sales report completed for {ReportDate}. Stores processed: {Count}",
            startDate,
            stores.Count);
    }
}

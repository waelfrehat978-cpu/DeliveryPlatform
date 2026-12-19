
using DeliveryPlatform.Data.Context;
using DeliveryPlatform.Data.Entities;
using DeliveryPlatform.Data.Enums;
using DeliveryPlatform.Service.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DeliveryPlatform.Api.Jobs;

public class DailyReportNotificationJob
{
    private readonly DeliveryPlatformDbContext _context;
    private readonly INotificationEngine _notificationEngine;
    private readonly ILogger<DailyReportNotificationJob> _logger;

    public DailyReportNotificationJob(
        DeliveryPlatformDbContext context,
        INotificationEngine notificationEngine,
        ILogger<DailyReportNotificationJob> logger)
    {
        _context = context;
        _notificationEngine = notificationEngine;
        _logger = logger;
    }

    public async Task ExecuteAsync(DateTime reportDate)
    {
        // جلب تقارير اليوم المطلوب مع بيانات المتجر والـ Partner
        var reports = await _context.DailyReports
            .AsNoTracking()
            .Where(r => r.ReportDateUtc == reportDate.Date)
            .Select(r => new
            {
                Report = r,
                StoreName = r.Store.Name,
                Partner = _context.Users
                    .Where(u =>
                        u.Role == UserRole.Partner &&
                        u.StoreId == r.StoreId)
                    .Select(u => new
                    {
                        u.Email
                    })
                    .FirstOrDefault()
            })
            .ToListAsync();

        var sentCount = 0;

        foreach (var item in reports)
        {
            if (item.Partner?.Email is null)
            {
                _logger.LogWarning(
                    "No Partner email found for Store {StoreId}",
                    item.Report.StoreId);

                continue;
            }

            var report = item.Report;

            var subject = $"Daily Sales Report - {item.StoreName}";

            var message = $"""
                Daily Sales Report
                Store: {item.StoreName}
                Report Date: {report.ReportDateUtc:yyyy-MM-dd}
                Order Count: {report.OrderCount}
                Total Revenue: {report.TotalRevenue}
                Top Selling Product: {report.TopSellingProductName ?? "N/A"}
                Top Selling Quantity: {report.TopSellingQuantity}
                """;

            await _notificationEngine.SendAsync(
                item.Partner.Email,
                subject,
                message);

            sentCount++;
        }

        _logger.LogInformation(
            "Daily report notifications completed for {ReportDate}. Notifications logged: {Count}",
            reportDate.Date,
            sentCount);
    }
}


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
    private readonly IClockService _clock;

    public DailyReportNotificationJob(
        DeliveryPlatformDbContext context,
        INotificationEngine notificationEngine,
        ILogger<DailyReportNotificationJob> logger,
        IClockService clock)
    {
        _context = context;
        _notificationEngine = notificationEngine;
        _logger = logger;
        _clock = clock;
    }

    public async Task ExecuteAsync(DateTime reportDate)
    {
        var reports = await _context.DailyReports
            .AsNoTracking()
            .Where(r =>
                r.ReportDate == reportDate.Date &&
                r.NotificationSentAtUtc == null)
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
                Report Date: {report.ReportDate:yyyy-MM-dd}
                Order Count: {report.OrderCount}
                Total Revenue: {report.TotalRevenue}
                Top Selling Product: {report.TopSellingProductName ?? "N/A"}
                Top Selling Quantity: {report.TopSellingQuantity}
                """;

            await _notificationEngine.SendAsync(
                item.Partner.Email,
                subject,
                message);

            report.NotificationSentAtUtc = _clock.UtcNow;

            await _context.DailyReports
                .Where(r => r.Id == report.Id)
                .ExecuteUpdateAsync(setters =>
                    setters.SetProperty(
                        r => r.NotificationSentAtUtc,
                        report.NotificationSentAtUtc));

            sentCount++;
        }

        _logger.LogInformation(
            "Daily report notifications completed for {ReportDate}. Notifications sent: {Count}",
            reportDate.Date,
            sentCount);
    }
}

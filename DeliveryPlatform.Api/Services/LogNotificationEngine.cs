
using DeliveryPlatform.Service.Interfaces;
using Microsoft.Extensions.Logging;

namespace DeliveryPlatform.Api.Services;

public class LogNotificationEngine : INotificationEngine
{
    private readonly ILogger<LogNotificationEngine> _logger;

    public LogNotificationEngine(
        ILogger<LogNotificationEngine> logger)
    {
        _logger = logger;
    }

    public Task SendAsync(
        string recipient,
        string subject,
        string message)
    {
        _logger.LogInformation(
            """
            Notification Sent (Simulated)
            Recipient: {Recipient}
            Subject: {Subject}
            Message: {Message}
            """,
            recipient,
            subject,
            message);

        return Task.CompletedTask;
    }
}

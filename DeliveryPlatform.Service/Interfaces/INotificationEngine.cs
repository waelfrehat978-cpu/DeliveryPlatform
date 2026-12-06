
namespace DeliveryPlatform.Service.Interfaces;

public interface INotificationEngine
{
    Task SendAsync(
        string recipient,
        string subject,
        string message);
}

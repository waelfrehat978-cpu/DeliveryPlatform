
using DeliveryPlatform.Service.Interfaces;
using Hangfire;

namespace DeliveryPlatform.Api.Services;

public class OtpSmsJobQueue : IOtpSmsJobQueue
{
    private readonly IBackgroundJobClient _backgroundJobClient;

    public OtpSmsJobQueue(
        IBackgroundJobClient backgroundJobClient)
    {
        _backgroundJobClient = backgroundJobClient;
    }

    public void Enqueue(string phoneNumber, string message)
    {
        _backgroundJobClient.Enqueue<ISmsSender>(
            smsSender => smsSender.SendAsync(
                phoneNumber,
                message));
    }
}
//Enqueue بتضيف مهمة إلى Hangfire، وHangfire لاحقاً بجيب ISmsSender من Dependency Injection وينفّذ SendAsync من خلال Worker.
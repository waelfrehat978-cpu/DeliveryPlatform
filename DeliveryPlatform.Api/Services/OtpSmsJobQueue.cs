using DeliveryPlatform.Service.Interfaces;
using Hangfire;
using DeliveryPlatform.Api.Jobs;
namespace DeliveryPlatform.Api.Services;

public class OtpSmsJobQueue : IOtpSmsJobQueue
{
    private readonly IBackgroundJobClient _backgroundJobClient;

    public OtpSmsJobQueue(
        IBackgroundJobClient backgroundJobClient)
    {
        _backgroundJobClient = backgroundJobClient;
    }

    public void Enqueue(int otpCodeId)
    {
        _backgroundJobClient.Enqueue<OtpTextJob>(
            job => job.SendAsync(otpCodeId));
    }
}
//Enqueue بتضيف مهمة إلى Hangfire، وHangfire لاحقاً بجيب ISmsSender من Dependency Injection وينفّذ SendAsync من خلال Worker.
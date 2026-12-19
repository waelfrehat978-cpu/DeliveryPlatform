using DeliveryPlatform.Service.Helpers;
using Hangfire;
using DeliveryPlatform.Service.Interfaces;

namespace DeliveryPlatform.Api.Jobs;

public class NightlySalesReportOrchestratorJob
{
    private readonly IClockService _clock;

    public NightlySalesReportOrchestratorJob(
        IClockService clock)
    {
        _clock = clock;
    }

    public void Execute()
    {
 
        var reportDate = AmmanCalendar.Today(_clock.UtcNow).AddDays(-1);

        // تشغيل مهمة إنشاء التقرير
        var reportJobId = BackgroundJob.Enqueue<NightlySalesReportJob>(
            job => job.ExecuteAsync(reportDate));

        // إرسال الإشعارات فقط بعد نجاح إنشاء التقرير
        BackgroundJob.ContinueJobWith<DailyReportNotificationJob>(
            reportJobId,
            job => job.ExecuteAsync(reportDate));
    }
}

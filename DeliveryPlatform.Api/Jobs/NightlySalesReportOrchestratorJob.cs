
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
        // تحديد تاريخ التقرير: أمس بتوقيت UTC
        var reportDate = _clock.UtcNow.Date.AddDays(-1);

        // تشغيل مهمة إنشاء التقرير
        var reportJobId = BackgroundJob.Enqueue<NightlySalesReportJob>(
            job => job.ExecuteAsync(reportDate));

        // إرسال الإشعارات فقط بعد نجاح إنشاء التقرير
        BackgroundJob.ContinueJobWith<DailyReportNotificationJob>(
            reportJobId,
            job => job.ExecuteAsync(reportDate));
    }
}

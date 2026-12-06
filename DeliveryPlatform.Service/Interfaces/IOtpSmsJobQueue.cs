
namespace DeliveryPlatform.Service.Interfaces;

public interface IOtpSmsJobQueue
{
    void Enqueue(string phoneNumber, string message);
}
//وظيفته: واجهة تسمح لـ OtpService بطلب إضافة مهمة، بدون ما يعرف تفاصيل Hangfire.
namespace DeliveryPlatform.Service.Interfaces;

public interface IOtpSmsJobQueue
{
    void Enqueue(int otpCodeId);
}
//وظيفته: واجهة تسمح لـ OtpService بطلب إضافة مهمة، بدون ما يعرف تفاصيل Hangfire.
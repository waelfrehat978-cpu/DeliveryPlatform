
namespace DeliveryPlatform.Data.Entities
{
    public class DailyReport : BaseEntity
    {
        // المتجر الذي يخصه التقرير
        public int StoreId { get; set; }
        public Store Store { get; set; } = null!;

        // اليوم الذي يغطيه التقرير بتوقيت UTC
        public DateTime ReportDateUtc { get; set; }

        // عدد الطلبات التي وصلت إلى Delivered
        public int OrderCount { get; set; }

        // مجموع إيرادات الطلبات المكتملة
        public decimal TotalRevenue { get; set; }

        // المنتج الأكثر مبيعًا، وقد يكون null إذا لم توجد مبيعات
        public int? TopSellingProductId { get; set; }
        public Product? TopSellingProduct { get; set; }

        // نحفظ الاسم حتى يبقى التقرير مفهومًا لو تغير اسم المنتج لاحقًا
        public string? TopSellingProductName { get; set; }

        // مجموع الكمية المباعة من المنتج الأكثر مبيعًا
        public int TopSellingQuantity { get; set; }
    }
}

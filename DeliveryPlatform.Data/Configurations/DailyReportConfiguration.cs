
using DeliveryPlatform.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DeliveryPlatform.Data.Configurations
{
    public class DailyReportConfiguration
        : IEntityTypeConfiguration<DailyReport>
    {
        public void Configure(EntityTypeBuilder<DailyReport> entity)
        {
            entity.ToTable("DailyReport");

            entity.HasKey(r => r.Id);

            entity.Property(r => r.ReportDate)
                .HasColumnType("date")
                .IsRequired();

            entity.Property(r => r.TotalRevenue)
                .HasPrecision(18, 2);

            entity.Property(r => r.TopSellingProductName)
                .HasMaxLength(200);
            entity.Property(r => r.NotificationSentAtUtc)
    .IsRequired(false);
            // منع إنشاء أكثر من تقرير لنفس المتجر في نفس اليوم
            entity.HasIndex(r => new
            {
                r.StoreId,
                r.ReportDate
            })
            .IsUnique();

            entity.HasOne(r => r.Store)
                .WithMany()
                .HasForeignKey(r => r.StoreId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(r => r.TopSellingProduct)
                .WithMany()
                .HasForeignKey(r => r.TopSellingProductId)
                .OnDelete(DeleteBehavior.Restrict);
        }
    }
}

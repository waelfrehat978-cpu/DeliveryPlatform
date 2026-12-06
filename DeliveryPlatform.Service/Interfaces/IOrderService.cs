
using DeliveryPlatform.Service.DTOs;
using DeliveryPlatform.Service.DTOs.Orders;

namespace DeliveryPlatform.Service.Interfaces
{
    public interface IOrderService
    {
        Task<OrderResponseDto> CreateOrderAsync(
            CreateOrderDto request,
            string? idempotencyKey);

        Task<OrderDetailsDto> GetOrderByIdAsync(int orderId);

        Task<PagedResultDto<CustomerOrderSummaryDto>> GetCustomerOrdersAsync(
            int customerId,
            int page,
            int pageSize);

        Task<OrderResponseDto> UpdateOrderStatusAsync(
            int orderId,
            UpdateOrderStatusDto request);

        Task<int> DeclineAbandonedPendingOrdersAsync();/*
                                                        Task: لأن العملية غير متزامنة.

int: حتى ترجع عدد الطلبات التي تم رفضها تلقائيًا.
                                                        */
    }
}


using Microsoft.Data.SqlClient;
using DeliveryPlatform.Data.Auditing;
using DeliveryPlatform.Data.Context;
using DeliveryPlatform.Data.Entities;
using DeliveryPlatform.Data.Enums;
using DeliveryPlatform.Data.Interfaces;
using DeliveryPlatform.Service.DTOs;
using DeliveryPlatform.Service.DTOs.Addresses;
using DeliveryPlatform.Service.DTOs.Orders;
using DeliveryPlatform.Service.Exceptions;
using DeliveryPlatform.Service.Interfaces;
using DeliveryPlatform.Service.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Data;
using Microsoft.EntityFrameworkCore.Storage;
using System.Security.Cryptography;

namespace DeliveryPlatform.Service.Services
{
    public class OrderService : IOrderService
    {
        private readonly IAuditScope _auditScope;
        private readonly IClockService _clock;
        private readonly DeliveryPlatformDbContext _context;
        private readonly OrderOptions _orderOptions;
        private readonly IResourceAuthorizationService _resourceAuthorization;
        private readonly ICurrentUser _currentUser;


        public OrderService(
            DeliveryPlatformDbContext context,
            IOptions<OrderOptions> orderOptions,
            IResourceAuthorizationService resourceAuthorization,
            ICurrentUser currentUser,
            IClockService clock,
            IAuditScope auditScope)
        {
            _context = context;
            _orderOptions = orderOptions.Value;
            _resourceAuthorization = resourceAuthorization;
            _currentUser = currentUser;
            _clock = clock;
            _auditScope = auditScope;
        }

        private static readonly Dictionary<OrderStatus, OrderStatus[]> AllowedTransitions = new()
        {
            [OrderStatus.Pending] = new[]
            {
                OrderStatus.Accepted,
                OrderStatus.Declined
            },
            [OrderStatus.Accepted] = new[]
            {
                OrderStatus.Preparing,
                OrderStatus.Declined
            },
            [OrderStatus.Preparing] = new[]
            {
                OrderStatus.OutForDelivery,
                OrderStatus.Declined
            },
            [OrderStatus.OutForDelivery] = new[]
            {
                OrderStatus.Delivered
            }
        };

        private static bool IsUniqueConstraintViolation(
            DbUpdateException exception)
        {
            var sqlException =
                exception.GetBaseException() as SqlException;

            return sqlException != null &&
                   (sqlException.Number == 2601 ||
                    sqlException.Number == 2627);
        }

        private static bool IsDuplicateOrderCode(
            DbUpdateException exception)
        {
            var isUniqueViolation =
                IsUniqueConstraintViolation(exception);

            var message = exception.GetBaseException().Message;

            return isUniqueViolation &&
                   message.Contains("IX_Order_OrderCode");
        }

        // Create Order
        public async Task<OrderResponseDto> CreateOrderAsync(
            CreateOrderDto request,
            string? idempotencyKey)
        {
            if (_currentUser.Role != UserRole.Customer)
            {
                throw new ForbiddenException(
                    "You are not allowed to create orders.");
            }

            if (!_currentUser.CustomerId.HasValue)
            {
                throw new ForbiddenException(
                    "You do not have access to this customer.");
            }

            int customerId = _currentUser.CustomerId.Value;

            await _resourceAuthorization.EnsureCustomerAccessAsync(
                customerId);

            if (idempotencyKey != null &&
                (string.IsNullOrWhiteSpace(idempotencyKey) ||
                 idempotencyKey.Length > 100))
            {
                throw new ValidationException(
                    "Idempotency-Key",
                    "Idempotency key must be between 1 and 100 characters.");
            }

            await using var transaction =
                await _context.Database.BeginTransactionAsync(
                    IsolationLevel.ReadCommitted);

            try
            {
                // Lock requests using the same customer and key.
                if (idempotencyKey != null)
                {
                    var sequenceConnection =
                        _context.Database.GetDbConnection();

                    await using var lockCommand =
                        sequenceConnection.CreateCommand();

                    lockCommand.Transaction =
                        transaction.GetDbTransaction();

                    lockCommand.CommandText = """
                        DECLARE @result int;

                        EXEC @result = sys.sp_getapplock
                            @Resource = @Resource,
                            @LockMode = 'Exclusive',
                            @LockOwner = 'Transaction',
                            @LockTimeout = 10000;

                        SELECT @result;
                        """;

                    var resourceParameter =
                        lockCommand.CreateParameter();

                    resourceParameter.ParameterName = "@Resource";
                    resourceParameter.Value =
                        $"OrderIdempotency:{customerId}:{idempotencyKey}";

                    lockCommand.Parameters.Add(resourceParameter);

                    var lockResult = Convert.ToInt32(
                        await lockCommand.ExecuteScalarAsync());

                    if (lockResult < 0)
                    {
                        throw new BusinessRuleException(
                            "Could not acquire the idempotency lock. Please retry.");
                    }

                    var existingOrder = await _context.Orders
                        .AsNoTracking()
                        .Include(o => o.OrderLines)
                        .FirstOrDefaultAsync(o =>
                            o.CustomerId == customerId &&
                            o.IdempotencyKey == idempotencyKey);

                    if (existingOrder != null)
                    {
                        await transaction.CommitAsync();

                        return MapOrderToResponse(existingOrder);
                    }
                }

                // Validate request after checking the existing key.
                if (request.Items == null || !request.Items.Any())
                {
                    throw new ValidationException(
                        "Items",
                        "Order must contain at least one item.");
                }

                if (!Enum.IsDefined(
                    typeof(PaymentMethod),
                    request.PaymentMethod))
                {
                    throw new ValidationException(
                        "PaymentMethod",
                        "Invalid payment method.");
                }

                if (request.Items.Any(i => i.ProductId <= 0))
                {
                    throw new ValidationException(
                        "Items",
                        "Product ID must be greater than zero.");
                }

                var productIds = request.Items
                    .Select(i => i.ProductId)
                    .ToList();

                if (productIds.Distinct().Count() != productIds.Count)
                {
                    throw new ValidationException(
                        "Items",
                        "Duplicate products are not allowed.");
                }

                var storeExists = await _context.Stores
                    .AnyAsync(s => s.Id == request.StoreId);

                if (!storeExists)
                {
                    throw new NotFoundException("Store not found.");
                }

                var addressExists = await _context.Addresses
                    .AnyAsync(a =>
                        a.Id == request.AddressId &&
                        a.CustomerId == customerId);

                if (!addressExists)
                {
                    throw new NotFoundException(
                        $"Address {request.AddressId} was not found for customer {customerId}.");
                }

                var products = new List<Product>();

                foreach (var productId in productIds.OrderBy(id => id))
                {
                    var product = await _context.Products
                        .FromSqlInterpolated($"""
                            SELECT *
                            FROM dbo.Product WITH (UPDLOCK, ROWLOCK)
                            WHERE Id = {productId}
                              AND StoreId = {request.StoreId}
                            """)
                        .FirstOrDefaultAsync();

                    if (product == null)
                    {
                        throw new NotFoundException(
                            "One or more products were not found in this store.");
                    }

                    products.Add(product);
                }

                decimal subtotal = 0;

                foreach (var item in request.Items)
                {
                    var product = products.First(
                        p => p.Id == item.ProductId);

                    if (product.StockQuantity < item.Quantity)
                    {
                        throw new BusinessRuleException(
                            $"Insufficient stock for {product.Name}.");
                    }

                    subtotal += product.Price * item.Quantity;
                }

                decimal deliveryFee = _orderOptions.DeliveryFee;

                var orderCode = await CreateOrderCodeAsync();

                var order = new Order
                {
                    OrderCode = orderCode,
                    CustomerId = customerId,
                    StoreId = request.StoreId,
                    AddressId = request.AddressId,
                    Status = OrderStatus.Pending,
                    Subtotal = subtotal,
                    DeliveryFee = deliveryFee,
                    Total = subtotal + deliveryFee,
                    PaymentMethod = request.PaymentMethod,
                    IdempotencyKey = idempotencyKey
                };

                foreach (var item in request.Items.OrderBy(i => i.ProductId))
                {
                    var product = products.First(
                        p => p.Id == item.ProductId);

                    order.OrderLines.Add(new OrderLine
                    {
                        Order = order,
                        ProductId = product.Id,
                        ProductName = product.Name,
                        Quantity = item.Quantity,
                        UnitPrice = product.Price
                    });

                    product.StockQuantity -= item.Quantity;
                }

                _context.Orders.Add(order);

                _context.OrderStatusHistories.Add(
                    new OrderStatusHistory
                    {
                        Order = order,
                        Status = OrderStatus.Pending,
                        OldStatus = null,
                        Note = "Order created."
                    });

                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        await _context.SaveChangesAsync();
                        break;
                    }
                    catch (DbUpdateException ex)
                        when (IsDuplicateOrderCode(ex) && attempt != 3)
                    {
                        order.OrderCode = await CreateOrderCodeAsync();
                    }
                }

                await transaction.CommitAsync();

                return MapOrderToResponse(order);
            }
            catch (DbUpdateException ex)
                when (idempotencyKey != null &&
                      IsUniqueConstraintViolation(ex))
            {
                await transaction.RollbackAsync();

                var existingOrder = await _context.Orders
                    .AsNoTracking()
                    .Include(o => o.OrderLines)
                    .FirstOrDefaultAsync(o =>
                        o.CustomerId == customerId &&
                        o.IdempotencyKey == idempotencyKey);

                if (existingOrder != null)
                {
                    return MapOrderToResponse(existingOrder);
                }

                throw;
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
        }

        // Builds a new order code from the date, a random part and the sequence.
        private async Task<string> CreateOrderCodeAsync()
        {
            var connection = _context.Database.GetDbConnection();

            await using var command = connection.CreateCommand();

            command.CommandText =
                "SELECT NEXT VALUE FOR dbo.OrderCodeSequence;";

            var currentTransaction =
                _context.Database.CurrentTransaction;

            if (currentTransaction != null)
            {
                command.Transaction =
                    currentTransaction.GetDbTransaction();
            }

            var sequenceResult = await command.ExecuteScalarAsync();

            var sequenceNumber = Convert.ToInt64(sequenceResult);
            var date = _clock.UtcNow;

            var randomPart = RandomNumberGenerator.GetInt32(
                0, 100_000);

            return $"{date:yyMM}{randomPart:D5}{sequenceNumber % 1000:D3}";
        }

        // Get Order By Id
        public async Task<OrderDetailsDto> GetOrderByIdAsync(int orderId)
        {
            if (orderId <= 0)
            {
                throw new ValidationException(
                    "orderId",
                    "Order ID must be greater than 0.");
            }

            await _resourceAuthorization.EnsureOrderAccessAsync(orderId);

            var order = await _context.Orders
                .AsNoTracking()
                .Include(o => o.Customer)
                .Include(o => o.Store)
                .Include(o => o.Address)
                .Include(o => o.OrderLines)
                .Include(o => o.StatusHistory)
                .FirstOrDefaultAsync(o => o.Id == orderId);

            if (order == null)
            {
                throw new NotFoundException(
                    $"Order {orderId} was not found.");
            }

            return new OrderDetailsDto
            {
                Id = order.Id,
                OrderCode = order.OrderCode,
                CreatedAtUtc = order.CreatedAtUtc,
                Status = order.Status,
                PaymentMethod = order.PaymentMethod,
                Subtotal = order.Subtotal,
                DeliveryFee = order.DeliveryFee,
                Total = order.Total,

                CustomerId = order.CustomerId,
                CustomerName =
                    $"{order.Customer.FirstName} {order.Customer.LastName}",

                StoreId = order.StoreId,
                StoreName = order.Store.Name,

                Address = new AddressResponseDto
                {
                    Id = order.Address.Id,
                    CustomerId = order.Address.CustomerId,
                    Label = order.Address.Label,
                    Street = order.Address.Street,
                    City = order.Address.City,
                    Latitude = order.Address.Latitude,
                    Longitude = order.Address.Longitude,
                    IsDefault = order.Address.IsDefault
                },

                Lines = order.OrderLines
                    .Select(line => new OrderLineResponseDto
                    {
                        ProductId = line.ProductId,
                        ProductName = line.ProductName,
                        Quantity = line.Quantity,
                        UnitPrice = line.UnitPrice,
                        LineTotal = line.Quantity * line.UnitPrice
                    })
                    .ToList(),

                StatusHistory = order.StatusHistory
                    .OrderBy(h => h.Id)
                    .Select(h => new OrderStatusHistoryDto
                    {
                        OldStatus = h.OldStatus,
                        Status = h.Status,
                        ChangedAtUtc = h.CreatedAtUtc,
                        Note = h.Note
                    })
                    .ToList()
            };
        }

        // Get Customer Orders
        public async Task<PagedResultDto<CustomerOrderSummaryDto>>
            GetCustomerOrdersAsync(
                int customerId,
                int page,
                int pageSize)
        {
            if (customerId <= 0)
            {
                throw new ValidationException(
                    "customerId",
                    "Customer ID must be greater than 0.");
            }

            if (page < 1 || pageSize < 1 || pageSize > 100)
            {
                throw new ValidationException(
                    "page",
                    "Invalid pagination values.");
            }

            if (_currentUser.Role == UserRole.Customer)
            {
                if (!_currentUser.CustomerId.HasValue)
                {
                    throw new ForbiddenException(
                        "You do not have access to this customer.");
                }

                customerId = _currentUser.CustomerId.Value;
            }
            else if (_currentUser.Role != UserRole.Admin)
            {
                throw new ForbiddenException(
                    "You are not allowed to access customer orders.");
            }

            await _resourceAuthorization.EnsureCustomerAccessAsync(
                customerId);

            var query = _context.Orders
                .Where(o => o.CustomerId == customerId);

            var totalCount = await query.CountAsync();

            var orders = await query
                .OrderByDescending(o => o.CreatedAtUtc)
                .ThenByDescending(o => o.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(o => new CustomerOrderSummaryDto
                {
                    Id = o.Id,
                    OrderCode = o.OrderCode,
                    CreatedAtUtc = o.CreatedAtUtc,
                    Status = o.Status,
                    StoreName = o.Store.Name,
                    LineCount = o.OrderLines.Count,
                    Total = o.Total
                })
                .ToListAsync();

            return new PagedResultDto<CustomerOrderSummaryDto>
            {
                Items = orders,
                TotalCount = totalCount,
                Page = page,
                PageSize = pageSize
            };
        }

        // Update Order Status
        public async Task<OrderResponseDto> UpdateOrderStatusAsync(
            int orderId,
            UpdateOrderStatusDto request)
        {
            if (orderId <= 0)
            {
                throw new ValidationException(
                    "orderId",
                    "Order ID must be greater than 0.");
            }

            if (!Enum.IsDefined(typeof(OrderStatus), request.Status))
            {
                throw new ValidationException(
                    "Status",
                    "Invalid order status.");
            }

            await using var transaction =
                await _context.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable);

            try
            {
                await _resourceAuthorization.EnsureOrderAccessAsync(orderId);

                var order = await _context.Orders
                    .Include(o => o.OrderLines)
                    .FirstOrDefaultAsync(o => o.Id == orderId);

                if (order == null)
                {
                    throw new NotFoundException("Order not found.");
                }

                if (_currentUser.Role != UserRole.Admin)
                {
                    var allowedStatuses = AllowedTransitions.TryGetValue(
                        order.Status,
                        out var nextStatuses)
                            ? nextStatuses
                            : Array.Empty<OrderStatus>();

                    if (!allowedStatuses.Contains(request.Status))
                    {
                        var allowedText = allowedStatuses.Length == 0
                            ? "nothing, because this status is final"
                            : string.Join(", ", allowedStatuses);

                        throw new BusinessRuleException(
                            $"Cannot change order status from {order.Status} to {request.Status}. Allowed: {allowedText}.");
                    }
                }

                using (_auditScope.Enable())
                {
                    var oldStatus = order.Status;

                    if ((request.Status == OrderStatus.Declined ||
                         request.Status == OrderStatus.Cancelled) &&
                        (oldStatus == OrderStatus.Pending ||
                         oldStatus == OrderStatus.Accepted ||
                         oldStatus == OrderStatus.Preparing))
                    {
                        foreach (var line in order.OrderLines)
                        {
                            var product = await _context.Products
                                .FirstOrDefaultAsync(
                                    p => p.Id == line.ProductId);

                            if (product != null)
                            {
                                product.StockQuantity += line.Quantity;
                            }
                        }
                    }

                    order.Status = request.Status;

                    _context.OrderStatusHistories.Add(
                        new OrderStatusHistory
                        {
                            OrderId = order.Id,
                            OldStatus = oldStatus,
                            Status = request.Status,
                            Note = request.Note
                        });

                    await _context.SaveChangesAsync();
                }

                await transaction.CommitAsync();

                return MapOrderToResponse(order);
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
        }

        // Mapping
        private static OrderResponseDto MapOrderToResponse(Order order)
        {
            return new OrderResponseDto
            {
                Id = order.Id,
                OrderCode = order.OrderCode,
                CustomerId = order.CustomerId,
                StoreId = order.StoreId,
                AddressId = order.AddressId,
                Status = order.Status,
                Subtotal = order.Subtotal,
                DeliveryFee = order.DeliveryFee,
                Total = order.Total,
                PaymentMethod = order.PaymentMethod,

                Items = order.OrderLines.Select(line =>
                    new OrderLineResponseDto
                    {
                        ProductId = line.ProductId,
                        ProductName = line.ProductName,
                        Quantity = line.Quantity,
                        UnitPrice = line.UnitPrice,
                        LineTotal = line.Quantity * line.UnitPrice
                    }).ToList()
            };
        }

        // Decline abandoned pending orders
        public async Task<int> DeclineAbandonedPendingOrdersAsync()
        {
            // تحديد الوقت الذي يفصل بين الطلبات القديمة والجديدة (30 دقيقة)
            var cutoffTime = _clock.UtcNow.AddMinutes(-30);

            // تحديد حجم كل دفعة حتى لا نحمل جميع الطلبات القديمة دفعة واحدة
            const int batchSize = 100;

            // حفظ آخر رقم طلب تمت معالجته لاستخدامه في الدفعة التالية
            var lastOrderId = 0;

            // عدّاد لحساب عدد الطلبات التي تم رفضها بنجاح
            var declinedCount = 0;

            while (true)
            {
                // جلب أرقام 100 طلب كحد أقصى في كل مرة
                var abandonedOrderIds = await _context.Orders
                    .Where(o =>
                        o.Id > lastOrderId &&
                        o.Status == OrderStatus.Pending &&
                        o.CreatedAtUtc <= cutoffTime &&
                        !o.IsDeleted)
                    .OrderBy(o => o.Id)
                    .Select(o => o.Id)
                    .Take(batchSize)
                    .ToListAsync();

                if (abandonedOrderIds.Count == 0)
                {
                    break;
                }

                lastOrderId = abandonedOrderIds[^1];

                foreach (var orderId in abandonedOrderIds)
                {
                    await using var transaction =
                        await _context.Database.BeginTransactionAsync(
                            IsolationLevel.Serializable);

                    try
                    {
                        var order = await _context.Orders
                            .Include(o => o.OrderLines)
                                .ThenInclude(line => line.Product)
                            .FirstOrDefaultAsync(o =>
                                o.Id == orderId &&
                                o.Status == OrderStatus.Pending &&
                                !o.IsDeleted);

                        if (order is null)
                        {
                            await transaction.CommitAsync();
                            _context.ChangeTracker.Clear();
                            continue;
                        }

                        using (_auditScope.Enable())
                        {
                            // Restore stock once within this transaction.
                            foreach (var line in order.OrderLines)
                            {
                                if (line.Product is not null)
                                {
                                    line.Product.StockQuantity += line.Quantity;
                                }
                            }

                          

                            order.Status = OrderStatus.Declined;

                            order.StatusHistory.Add(
                                new OrderStatusHistory
                                {
                                    OldStatus = OrderStatus.Pending,
                                    Status = OrderStatus.Declined,
                                    Note = "Automatically declined because the order remained pending for more than 30 minutes."
                                });

                            await _context.SaveChangesAsync();
                        }

                        await transaction.CommitAsync();

                        declinedCount++;

                        _context.ChangeTracker.Clear();
                    }
                    catch
                    {
                        await transaction.RollbackAsync();
                        _context.ChangeTracker.Clear();
                        throw;
                    }
                }
            }

            return declinedCount;
        }
    }
}

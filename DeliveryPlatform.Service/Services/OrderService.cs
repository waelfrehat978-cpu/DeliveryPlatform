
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

        // الحالات المسموح الانتقال إليها من كل حالة طلب.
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

        // التحقق مما إذا كان الخطأ ناتجًا عن انتهاك قيد فريد في قاعدة البيانات.
        private static bool IsUniqueConstraintViolation(DbUpdateException exception)
        {
            var sqlException =
                exception.GetBaseException() as SqlException;

            return sqlException != null &&
                   (sqlException.Number == 2601 ||
                    sqlException.Number == 2627);
        }

        // التحقق مما إذا كان انتهاك القيد الفريد متعلقًا برقم الطلب تحديدًا.
        private static bool IsDuplicateOrderCode(DbUpdateException exception)
        {
            var isUniqueViolation =
                IsUniqueConstraintViolation(exception);

            var message = exception.GetBaseException().Message;

            return isUniqueViolation &&
                   message.Contains("IX_Order_OrderCode");
        }

        // التحقق من صلاحية المستخدم قبل السماح له بإنشاء طلب.
        private async Task<(int CustomerId, string IdempotencyKey)>  EnsureCreateOrderAccessAsync(string? idempotencyKey)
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

            // يجب أن تكون قيمة Idempotency-Key بصيغة GUID صحيحة.
            // نستخدم الصيغة القياسية حتى تكون المقارنة والتخزين موحدين.
            if (!Guid.TryParse(idempotencyKey, out var parsedKey))
            {
                throw new ValidationException(
                    "Idempotency-Key",
                    "A valid GUID is required.");
            }

            return (customerId, parsedKey.ToString("D"));
        }

        // التحقق من صحة بيانات الطلب قبل إنشائه.
        private async Task EnsureCreateOrderRequestAsync( CreateOrderDto request,int customerId)
        {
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

            // التأكد من وجود المتجر في قاعدة البيانات.
            var storeExists = await _context.Stores
                .AnyAsync(s => s.Id == request.StoreId);

            if (!storeExists)
            {
                throw new NotFoundException("Store not found.");
            }

            // التأكد من أن العنوان موجود ويتبع للعميل نفسه.
            var addressExists = await _context.Addresses
                .AnyAsync(a =>
                    a.Id == request.AddressId &&
                    a.CustomerId == customerId);

            if (!addressExists)
            {
                throw new NotFoundException(
                    $"Address {request.AddressId} was not found for customer {customerId}.");
            }
        }

        // إنشاء طلب جديد.
        public async Task<OrderResponseDto> CreateOrderAsync(CreateOrderDto request,string? idempotencyKey)
        {
            // الخطوة الأولى:
            // التحقق من صلاحيات المستخدم قبل البدء بإنشاء الطلب.
            // نتأكد من أن المستخدم عميل، وأن لديه CustomerId صالحًا،
            // وأنه يملك صلاحية الوصول، وأن مفتاح Idempotency هو GUID صحيح.
            var access = await EnsureCreateOrderAccessAsync(
                idempotencyKey);

            int customerId = access.CustomerId;

            // استخدام المفتاح بعد توحيد صيغته.
            idempotencyKey = access.IdempotencyKey;

            // الخطوة الثانية:
            // بدء معاملة في قاعدة البيانات.
            // المعاملة تجمع عمليات إنشاء الطلب وتعديل المخزون معًا.
            // إذا حدث خطأ قبل إتمام المعاملة، يمكن التراجع عن التغييرات.
            //
            // ReadCommitted تمنع قراءة بيانات لم تعتمدها معاملة أخرى بعد.
            await using var transaction =
                await _context.Database.BeginTransactionAsync(
                    IsolationLevel.ReadCommitted);

            try
            {
                // الخطوة الثالثة:
                // الحصول على اتصال قاعدة البيانات الحالي.
                // نحتاج الاتصال لتنفيذ أمر SQL خاص بقفل الطلبات المتكررة.
                var sequenceConnection =
                    _context.Database.GetDbConnection();

                await using var lockCommand =
                    sequenceConnection.CreateCommand();

                // ربط أمر القفل بالمعاملة الحالية.
                // بذلك يصبح القفل تابعًا لهذه المعاملة.
                lockCommand.Transaction =
                    transaction.GetDbTransaction();

                // الخطوة الرابعة:
                // طلب قفل حصري باستخدام sp_getapplock.
                //
                // نبني اسم القفل من رقم العميل ومفتاح Idempotency.
                // إذا وصل طلبان بنفس العميل ونفس المفتاح،
                // فلن يتمكنا من تنفيذ الجزء المحمي في الوقت نفسه.
                //
                // LockOwner = Transaction يعني أن SQL Server
                // يحرر القفل تلقائيًا عند اعتماد المعاملة أو التراجع عنها.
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

                // تنفيذ أمر القفل وقراءة النتيجة.
                // القيمة السالبة تعني أن قاعدة البيانات لم تتمكن من منح القفل.
                var lockResult = Convert.ToInt32(
                    await lockCommand.ExecuteScalarAsync());

                if (lockResult < 0)
                {
                    throw new BusinessRuleException(
                        "Could not acquire the idempotency lock. Please retry.");
                }

                // الخطوة الخامسة:
                // البحث عن طلب سابق باستخدام رقم العميل ومفتاح Idempotency.
                // AsNoTracking لأننا نريد قراءة الطلب فقط دون تتبعه للتعديل.
                // Include لتحميل تفاصيل المنتجات الموجودة داخل الطلب.
                var existingOrder = await _context.Orders
                    .AsNoTracking()
                    .Include(o => o.OrderLines)
                    .FirstOrDefaultAsync(o =>
                        o.CustomerId == customerId &&
                        o.IdempotencyKey == idempotencyKey);

                if (existingOrder != null)
                {
                    // إذا وجدنا طلبًا سابقًا بنفس المفتاح،
                    // نعيد الطلب القديم بدل إنشاء طلب جديد.
                    // هذا يمنع تكرار الطلب عند إعادة إرسال نفس العملية.
                    await transaction.CommitAsync();

                    return MapOrderToResponse(existingOrder);
                }

                // الخطوة السادسة:
                // التحقق من بيانات الطلب الجديد.
                // ننفذ هذا التحقق بعد البحث عن الطلب السابق،
                // حتى نعيد الطلب القديم إذا كانت العملية قد نجحت سابقًا.
                await EnsureCreateOrderRequestAsync(
                    request,
                    customerId);

                // الخطوة السابعة:
                // استخراج أرقام المنتجات المطلوبة.
                //
                // Select لاستخراج ProductId من كل عنصر.
                // Distinct لإزالة تكرار أرقام المنتجات من قائمة البحث فقط.
                //
                // هذا لا يحذف العناصر المكررة من الطلب نفسه.
                // الهدف هو تحميل كل منتج مرة واحدة من قاعدة البيانات.
                //
                // أبقينا OrderBy مؤقتًا حتى نصل إلى نقطة المراجعة السادسة.
                var productIds = request.Items
                    .Select(i => i.ProductId)
                    .Distinct()
                    .ToList();

                // الخطوة الثامنة:
                // إنشاء SQL Parameter مستقل لكل رقم منتج.
                //
                // مثلًا إذا كانت لدينا ثلاثة منتجات:
                // @p0 و @p1 و @p2
                //
                // استخدام Parameters يفصل القيم عن نص SQL،
                // ويحافظ على تنفيذ الاستعلام بطريقة آمنة.
                var parameters = productIds
                    .Select((id, index) =>
                        new SqlParameter($"@p{index}", id))
                    .ToArray();

                // جمع أسماء المعاملات لاستخدامها داخل IN.
                var parameterNames = string.Join(
                    ", ",
                    parameters.Select(p => p.ParameterName));

                // الخطوة التاسعة:
                // تحميل جميع المنتجات المطلوبة باستعلام واحد.
                //
                // بدل تنفيذ استعلام داخل foreach لكل منتج،
                // نجمع المنتجات المطلوبة ونحمّلها دفعة واحدة.
                //
                // UPDLOCK يطلب أقفال تحديث على صفوف المنتجات.
                // ROWLOCK يطلب استخدام أقفال على مستوى الصفوف.
                // الهدف حماية المخزون أثناء معالجة الطلبات المتزامنة.
                var sql = $"""
                    SELECT *
                    FROM dbo.Product WITH (UPDLOCK, ROWLOCK)
                    WHERE Id IN ({parameterNames})
                      AND StoreId = @storeId
                    """;

                // إضافة رقم المتجر كمعامل مستقل.
                // هذا يضمن تحميل المنتجات التابعة للمتجر المطلوب فقط.
                var sqlParameters = parameters
                    .Append(new SqlParameter("@storeId", request.StoreId))
                    .ToArray();

                // تنفيذ الاستعلام وتحميل المنتجات إلى الذاكرة.
                var products = await _context.Products
                    .FromSqlRaw(sql, sqlParameters)
                    .ToListAsync();

                // الخطوة العاشرة:
                // التأكد من أننا وجدنا جميع المنتجات المطلوبة.
                // إذا كان العدد مختلفًا، فهذا يعني أن منتجًا واحدًا على الأقل
                // غير موجود أو لا يتبع للمتجر المحدد.
                if (products.Count != productIds.Count)
                {
                    throw new NotFoundException(
                        "One or more products were not found in this store.");
                }

                // الخطوة الحادية عشرة:
                // تحويل قائمة المنتجات إلى Dictionary.
                //
                // المفتاح هو ProductId والقيمة هي كائن Product.
                // هذا يسمح بالوصول المباشر للمنتج باستخدام رقمه،
                // بدل البحث داخل القائمة في كل مرة.
                var productsById = products.ToDictionary(
                    p => p.Id);

                // الخطوة الثانية عشرة:
                // تجميع الكميات المطلوبة لكل منتج.
                //
                // قد يرسل العميل المنتج نفسه في أكثر من سطر.
                // مثال:
                // المنتج رقم 10، الكمية 2.
                // المنتج رقم 10، الكمية 3.
                //
                // GroupBy يجمع السطرين، ويصبح إجمالي الكمية 5.
                // لا نحذف الأسطر المكررة من الطلب،
                // وإنما نجمع الكميات فقط حتى نفحص المخزون بشكل صحيح.
                var requestedQuantities = request.Items
                    .GroupBy(i => i.ProductId)
                    .Select(g => new
                    {
                        ProductId = g.Key,
                        TotalQuantity = g.Sum(i => i.Quantity)
                    })
                    .ToList();

                // الخطوة الثالثة عشرة:
                // فحص المخزون باستخدام إجمالي الكمية المطلوبة لكل منتج.
                // هذا يمنع قبول الطلب إذا كانت الكمية المجمعة
                // أكبر من المخزون المتوفر.
                foreach (var requested in requestedQuantities)
                {
                    // الوصول إلى المنتج مباشرة من Dictionary.
                    var product = productsById[requested.ProductId];

                    if (product.StockQuantity < requested.TotalQuantity)
                    {
                        throw new BusinessRuleException(
                            $"Insufficient stock for {product.Name}.");
                    }
                }

                // الخطوة الرابعة عشرة:
                // حساب المجموع الفرعي للطلب.
                //
                // نستخدم المنتجات التي حملناها سابقًا في الذاكرة.
                // لا يوجد أي استعلام لقاعدة البيانات داخل هذه الحلقة.
                decimal subtotal = 0;

                foreach (var item in request.Items)
                {
                    var product = productsById[item.ProductId];

                    subtotal += product.Price * item.Quantity;
                }

                // قراءة رسوم التوصيل من الإعدادات.
                decimal deliveryFee = _orderOptions.DeliveryFee;

                // إنشاء رقم الطلب باستخدام التاريخ ورقم عشوائي وتسلسل قاعدة البيانات.
                var orderCode = await CreateOrderCodeAsync();

                // الخطوة الخامسة عشرة:
                // إنشاء كائن الطلب في الذاكرة وتجهيز بياناته.
                // لم يتم حفظ الطلب في قاعدة البيانات حتى هذه اللحظة.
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

                // الخطوة السادسة عشرة:
                // إنشاء أسطر الطلب وتخفيض المخزون.
                //
                // نستخدم Dictionary للوصول إلى المنتج من الذاكرة مباشرة.
                // لا يوجد استعلام لقاعدة البيانات داخل هذه الحلقة.
                //
                // كل عنصر في الطلب ينشئ OrderLine مستقلًا.
                // لذلك إذا تكرر المنتج في الطلب، تبقى الأسطر منفصلة.
                //
                // نعدل StockQuantity على الكائن المحمّل،
                // وEF Core يتتبع هذا التعديل ليحفظه لاحقًا.
                foreach (var item in request.Items)
                {
                    var product = productsById[item.ProductId];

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

                // الخطوة السابعة عشرة:
                // إضافة الطلب إلى ChangeTracker في EF Core.
                //
                // AddAsync لا ينفذ INSERT مباشرة في قاعدة البيانات.
                // هو يحدد حالة الكائن بأنها Added حتى يتولى EF Core حفظه لاحقًا.
                // عملية الحفظ الفعلية تتم عند استدعاء SaveChangesAsync.
                //
                // وبما أن الطلب يحتوي على OrderLines،
                // فإن EF Core يتتبع العناصر المرتبطة به أيضًا.
                await _context.Orders.AddAsync(order);

                // إضافة سجل يوضح أن الطلب أُنشئ بحالة Pending.
                // نستخدم العلاقة من خلال StatusHistory.
                order.StatusHistory.Add(
                    new OrderStatusHistory
                    {
                        Status = OrderStatus.Pending,
                        OldStatus = null,
                        Note = "Order created."
                    });

                // الخطوة الثامنة عشرة:
                // حفظ جميع التغييرات التي يتتبعها EF Core.
                //
                // تشمل العمليات:
                // - إضافة الطلب.
                // - إضافة أسطر الطلب.
                // - إضافة سجل الحالة الأول.
                // - تحديث مخزون المنتجات.
                //
                // إذا حدث تعارض في رقم الطلب مع القيد الفريد،
                // ننشئ رقمًا جديدًا ونعيد محاولة الحفظ.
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
                        // إنشاء رقم طلب جديد عند حدوث تعارض،
                        // ثم إعادة محاولة الحفظ.
                        order.OrderCode = await CreateOrderCodeAsync();
                    }
                }

                // الخطوة التاسعة عشرة:
                // اعتماد المعاملة بعد نجاح حفظ جميع التغييرات.
                // عند تنفيذ Commit تصبح التغييرات دائمة في قاعدة البيانات.
                await transaction.CommitAsync();

                // تحويل الطلب إلى DTO وإرجاعه للمستخدم.
                return MapOrderToResponse(order);
            }
            catch (DbUpdateException ex)
                when (idempotencyKey != null &&
                      IsUniqueConstraintViolation(ex))
            {
                // إذا حدث انتهاك لقيد فريد،
                // نتراجع عن المعاملة قبل محاولة البحث عن الطلب الموجود.
                await transaction.RollbackAsync();

                // نبحث مرة أخرى عن طلب يحمل نفس العميل ونفس المفتاح.
                // إذا وجدناه، فهذا يعني أن الطلب موجود بالفعل.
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

                // إذا لم يكن الخطأ بسبب طلب سابق بنفس المفتاح،
                // نعيد إطلاق الخطأ الأصلي حتى تتم معالجته بشكل صحيح.
                throw;
            }
            catch
            {
                // عند حدوث أي خطأ آخر، نتراجع عن جميع تغييرات المعاملة.
                // هذا يمنع حفظ جزء من الطلب دون بقية التغييرات.
                await transaction.RollbackAsync();
                throw;
            }
        }

        // إنشاء رقم طلب باستخدام التاريخ والجزء العشوائي والتسلسل.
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

        // جلب تفاصيل طلب محدد.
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

        // جلب طلبات عميل محدد مع دعم تقسيم النتائج إلى صفحات.
        public async Task<PagedResultDto<CustomerOrderSummaryDto>> GetCustomerOrdersAsync( int customerId,  int page,int pageSize)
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

        // تحديث حالة الطلب.
        public async Task<OrderResponseDto> UpdateOrderStatusAsync( int orderId, UpdateOrderStatusDto request)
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
                    await ApplyStatusChangeAsync(
                        order,
                        request.Status,
                        request.Note);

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

        // منطق مشترك لتغيير حالة الطلب وإرجاع المخزون عند الحاجة.
        private async Task ApplyStatusChangeAsync(  Order order,OrderStatus newStatus, string? note)
        {
            var oldStatus = order.Status;

            var stopsTheOrder =
                newStatus == OrderStatus.Declined ||
                newStatus == OrderStatus.Cancelled;

            var holdsStock =
                oldStatus == OrderStatus.Pending ||
                oldStatus == OrderStatus.Accepted ||
                oldStatus == OrderStatus.Preparing;

            if (stopsTheOrder && holdsStock)
            {
                // استخراج أرقام المنتجات الموجودة في أسطر الطلب.
                // Distinct يمنع تكرار رقم المنتج في قائمة البحث.
                var productIds = order.OrderLines
                    .Select(line => line.ProductId)
                    .Distinct()
                    .ToList();

                // تحميل جميع المنتجات باستعلام واحد بدل البحث عن كل منتج
                // باستعلام منفصل داخل الحلقة.
                var products = await _context.Products
                    .Where(p => productIds.Contains(p.Id))
                    .ToListAsync();

                // تحويل النتائج إلى Dictionary للوصول المباشر إلى المنتج.
                var productsById = products.ToDictionary(
                    p => p.Id);

                // هذه الحلقة تعمل على البيانات المحملة في الذاكرة.
                // لا تنفذ استعلامًا جديدًا لقاعدة البيانات لكل سطر.
                foreach (var line in order.OrderLines)
                {
                    if (productsById.TryGetValue(
                        line.ProductId,
                        out var product))
                    {
                        product.StockQuantity += line.Quantity;
                    }
                }
            }

            order.Status = newStatus;

            // إضافة سجل جديد لتوثيق تغيير حالة الطلب.
            _context.OrderStatusHistories.Add(
                new OrderStatusHistory
                {
                    OrderId = order.Id,
                    OldStatus = oldStatus,
                    Status = newStatus,
                    Note = note
                });
        }

        // تحويل كائن الطلب إلى DTO مناسب لإرجاعه في الاستجابة.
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

        // رفض الطلبات التي بقيت بحالة Pending لأكثر من 30 دقيقة.
        public async Task<int> DeclineAbandonedPendingOrdersAsync()
        {
            var cutoffTime = _clock.UtcNow.AddMinutes(-30);
            var declinedCount = 0;

            // جلب أرقام الطلبات القديمة التي ما زالت بحالة Pending.
            var abandonedOrderIds = await _context.Orders
                .Where(o =>
                    o.Status == OrderStatus.Pending &&
                    o.CreatedAtUtc <= cutoffTime &&
                    !o.IsDeleted)
                .Select(o => o.Id)
                .ToListAsync();

            // تتم معالجة كل طلب داخل معاملة مستقلة.
            // نعيد تحميل الطلب ونتحقق من حالته مرة أخرى،
            // حتى لا نرفض طلبًا غيّرت عملية أخرى حالته بعد الاستعلام الأول.
            foreach (var orderId in abandonedOrderIds)
            {
                await using var transaction =
                    await _context.Database.BeginTransactionAsync(
                        IsolationLevel.Serializable);

                try
                {
                    // إعادة تحميل الطلب مع أسطره والتأكد أنه ما زال Pending.
                    var order = await _context.Orders
                        .Include(o => o.OrderLines)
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

                    // استخدام منطق تغيير الحالة المشترك.
                    await ApplyStatusChangeAsync(
                        order,
                        OrderStatus.Declined,
                        "Automatically declined because the order remained pending for more than 30 minutes.");

                    // حفظ التغييرات مع تفعيل نطاق التدقيق.
                    using (_auditScope.Enable())
                    {
                        await _context.SaveChangesAsync();
                    }

                    await transaction.CommitAsync();

                    declinedCount++;

                    // تنظيف الكائنات المتتبعة قبل معالجة الطلب التالي.
                    _context.ChangeTracker.Clear();
                }
                catch
                {
                    await transaction.RollbackAsync();

                    // تنظيف الكائنات المتتبعة عند حدوث خطأ.
                    _context.ChangeTracker.Clear();

                    throw;
                }
            }

            return declinedCount;
        }
    }
}

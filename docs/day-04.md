
# Day 4 — Background Work

## Part 0 — Hangfire Setup and Dashboard

### 1. Objective

Set up Hangfire with SQL Server storage, start the Hangfire Server, and secure the Dashboard using the existing JWT authentication and Admin authorization.

### 2. Packages

Installed the following NuGet packages in `DeliveryPlatform.Api`:

- `Hangfire.AspNetCore` — 1.8.25
- `Hangfire.SqlServer` — 1.8.25

### 3. SQL Server Storage

Configured Hangfire to use the existing `DefaultConnection` connection string.

```csharp
builder.Services.AddHangfire(configuration =>
{
    configuration
        .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
        .UseSimpleAssemblyNameTypeSerializer()
        .UseRecommendedSerializerSettings()
        .UseSqlServerStorage(
            connectionString,
            new SqlServerStorageOptions
            {
                PrepareSchemaIfNecessary = true
            });
});

builder.Services.AddHangfireServer();
```

Hangfire automatically created its SQL Server storage tables.

No Entity Framework migration was required for Hangfire storage.

### 4. Dashboard Authentication

The Dashboard is available at:

`/hangfire`

It reuses the existing JWT authentication system.

The JWT Bearer configuration reads the Dashboard access-token cookie only for requests under `/hangfire`.

Cookie name:

`DeliveryPlatform.Hangfire.AccessToken`

The cookie is configured with:

- HttpOnly
- Secure
- SameSite Strict
- Path `/hangfire`

### 5. Dashboard Authorization

Created `AdminDashboardAuthorizationFilter`, implementing `IDashboardAuthorizationFilter`.

The filter checks:

1. The user is authenticated.
2. The user's role is `Admin`.

```csharp
public bool Authorize(DashboardContext context)
{
    var httpContext = context.GetHttpContext();

    return httpContext.User.Identity?.IsAuthenticated == true
        && httpContext.User.IsInRole("Admin");
}
```

The Dashboard uses this filter through `UseHangfireDashboard`.

### 6. Dashboard Session Endpoints

Added two endpoints to `AuthController`:

- `POST /api/v1/auth/hangfire-session`
  - Requires Admin authorization.
  - Uses the existing Bearer access token.
  - Creates an HttpOnly Dashboard cookie.

- `POST /api/v1/auth/hangfire-logout`
  - Requires Admin authorization.
  - Deletes the Dashboard cookie.

No separate Hangfire login system was introduced.

### 7. Verification

| Test | Expected Result | Observed Result |
|---|---|---|
| Application build | Successful | Successful |
| Hangfire SQL installation | Tables created | Successful |
| Hangfire Server startup | Server running | Successful |
| Admin creates Dashboard session | 200 OK | 200 OK |
| Partner attempts to create session | 403 Forbidden | 403 Forbidden |
| Admin opens Dashboard through Postman | Dashboard HTML | Successful |
| Admin opens Dashboard in Chrome | Dashboard visible | Successful |

### 8. Observed Hangfire Dashboard

The Dashboard showed:

- Hangfire version: 1.8.25
- SQL Server storage: `DeliveryPlatformDB`
- Schema version: 9
- Running servers: 1
- Jobs: 0

Zero jobs is expected because no background jobs have been added yet.

### 9. Result

Part 0 completed successfully.

Hangfire is configured with SQL Server storage, its Server is running, and its Dashboard is protected using the existing JWT authentication and Admin role authorization.



# Part 1 — Fire-and-Forget OTP SMS

## 1. Objective

The goal of this part was to move OTP SMS sending out of the HTTP request execution flow and execute it as a background job using Hangfire.

Previously, the OTP request directly awaited the SMS sender. Now, the API enqueues a background job and returns without waiting for the SMS sending operation to finish.

## 2. Implementation

The following components were added or updated:

- `IOtpSmsJobQueue`: Defines the contract for enqueueing OTP SMS jobs.
- `OtpSmsJobQueue`: Uses Hangfire's `IBackgroundJobClient` to enqueue the SMS sending operation.
- `OtpService`: Saves the OTP in the database and enqueues the SMS job instead of directly awaiting `ISmsSender.SendAsync`.
- `ISmsSender`: Remains responsible for executing the SMS sending operation.
- `LogSmsSender`: Simulates SMS sending by writing the message to application logs.

The job is enqueued using:

```csharp
_backgroundJobClient.Enqueue<ISmsSender>(
    smsSender => smsSender.SendAsync(
        phoneNumber,
        message));
```

## 3. Verification

The implementation was tested using Postman and Hangfire Dashboard.

Observed results:

- The OTP request returned HTTP 200.
- The OTP was saved in the `OtpCodes` database table.
- The SMS sending job appeared in Hangfire Dashboard.
- The job completed successfully with the `Succeeded` state.
- The application logs displayed the generated OTP message.

The Hangfire Dashboard showed successful jobs with no failed or currently processing jobs during the verification.

Note: `LogSmsSender` only logs the SMS message. No real SMS provider is integrated.

## 4. Trade-off: Faster API Response vs. OTP Delivery

Fire-and-forget allows the API to return a response without waiting for the SMS sending operation.

However, HTTP 200 does not guarantee that the customer has received the OTP.

The background job may execute shortly after the API response, so the customer may still need to wait for the OTP before continuing verification.

This approach improves request responsiveness but does not guarantee immediate SMS delivery.

## 5. Hangfire Retries and Duplicate SMS

Hangfire can retry a failed background job.

A possible scenario:

1. The SMS provider successfully sends the message.
2. An error occurs before Hangfire records the job as `Succeeded`.
3. Hangfire considers the execution unsuccessful.
4. Hangfire retries the job.
5. The customer may receive the same SMS more than once.

This is an example of at-least-once execution.

Duplicate SMS messages may cause confusion and additional provider costs.

## 6. Idempotency Consideration

Idempotency is a way to prevent the same logical operation from producing duplicate effects.

For SMS sending, we could use a unique operation key and persist the sending status.

Before sending, the job checks whether that operation has already been completed.

A unique database constraint and an atomic state transition can help prevent concurrent executions from sending the same message twice.

If the SMS provider supports idempotency keys, using the same key for retries provides an additional safeguard.

**Important:** Idempotency for SMS sending has not been implemented in this part. It is currently a design consideration.

# Part 2 — Automatically Decline Abandoned Pending Orders

## 1. Objective

The goal of this part was to create a recurring Hangfire job that automatically declines orders that remain in `Pending` status for more than 30 minutes.

The job runs every 5 minutes and performs the following operations:

1. Finds non-deleted orders that are still `Pending` and were created more than 30 minutes ago.
2. Changes the order status from `Pending` to `Declined`.
3. Returns the ordered product quantities to the store inventory.
4. Creates an `OrderStatusHistory` record.
5. Records the changes in the existing Audit Trail system.

The order is declined rather than cancelled because it has not left the store yet.

## 2. Implementation

### 2.1 Service Method

Added the following method to `IOrderService`:

```csharp
Task<int> DeclineAbandonedPendingOrdersAsync();
```

Implemented the method in `OrderService`.

The method:

- Uses `IClockService` to calculate the cutoff time (30 minutes ago).
- Processes orders in batches of 100 to avoid loading all matching orders into memory.
- Uses the order ID to move between batches.
- Rechecks that each order is still `Pending` before processing it.
- Uses a `Serializable` database transaction for each order.
- Loads `OrderLines` and their related `Product` entities using `Include` and `ThenInclude`.
- Returns each product quantity to inventory.
- Changes the order status to `Declined`.
- Adds an `OrderStatusHistory` record.
- Enables the existing Audit Scope while saving changes.
- Clears the EF Core Change Tracker after processing each order to prevent tracked entities from accumulating.

If another operation changes the order status before the job processes it, the job skips that order because it is no longer `Pending`.

### 2.2 Hangfire Job

Created `DeclineAbandonedOrdersJob` in:

`DeliveryPlatform.Api/Jobs/DeclineAbandonedOrdersJob.cs`

The job calls:

```csharp
_orderService.DeclineAbandonedPendingOrdersAsync();
```

It also logs the number of orders declined:

```csharp
_logger.LogInformation(
    "Abandoned orders job completed. Declined orders: {Count}",
    declinedCount);
```

### 2.3 Recurring Job Registration

Registered the job using `IRecurringJobManager` after the application is built.

Recurring job ID:

`decline-abandoned-orders`

Cron expression:

```text
*/5 * * * *
```

This schedules the job to run every 5 minutes.

The job uses the UTC time provided by the existing clock service when calculating the 30-minute cutoff.

## 3. Performance Considerations

The initial implementation loaded products separately for each order line.

This could result in many database queries when processing a large number of orders.

The implementation was improved by loading the related products together with the order:

```csharp
.Include(o => o.OrderLines)
    .ThenInclude(line => line.Product)
```

Batch processing was also introduced with a batch size of 100.

The Change Tracker is cleared after each processed order to avoid accumulating tracked entities during the job execution.

## 4. Transaction and Concurrency Handling

Each order is processed inside a `Serializable` transaction.

Before changing the order, the job checks again that its status is still `Pending`.

This is important because a Partner may accept an order while the recurring job is attempting to decline it.

The job must not decline an order that has already moved to another status.

The transaction groups the following changes:

- Returning product quantities to inventory.
- Changing the order status.
- Creating the order status history record.
- Saving the related audit records.

If an error occurs before the transaction commits, the transaction is rolled back.

## 5. Audit Trail

The job runs automatically without a logged-in user.

The existing Audit Trail system records the changes with a `NULL` `UserId`.

No fake Admin or System user was created.

The verification showed audit records for:

- The order status change.
- The product stock quantity change.

## 6. Verification

The implementation was tested using SQL Server, Hangfire Dashboard, and application logs.

### 6.1 Test Order

Created a test order through:

`POST /api/v1/orders`

The test order details were:

| Field | Value |
|---|---:|
| Order ID | 1500370 |
| Product ID | 160115 |
| Store ID | 267 |
| Ordered Quantity | 1 |
| Initial Status | Pending (0) |
| Initial Product Stock | 99 |

The order's `CreatedAtUtc` was updated in the test database to make it older than 30 minutes.

### 6.2 First Execution

Triggered the recurring job manually from Hangfire Dashboard.

Observed results:

| Test | Expected Result | Observed Result |
|---|---|---|
| Order status | Pending → Declined | Successful |
| Product stock | 99 → 100 | Successful |
| OrderStatusHistory | New record created | Successful |
| Order Audit Trail | Status change recorded | Successful |
| Product Audit Trail | Stock change recorded | Successful |
| Hangfire execution | Succeeded | Succeeded |

The application logs confirmed:

```text
Abandoned orders job completed. Declined orders: 1
```

The SQL logs also confirmed:

```text
"Status":{"Old":0,"New":5}
```

And:

```text
"StockQuantity":{"Old":99,"New":100}
```

The audit records had a `NULL` `UserId`, as expected for an automatic system operation.

### 6.3 Repeated Execution and Duplicate Stock Prevention

Triggered the job a second time.

The job checked for eligible orders again, but the test order was no longer `Pending`.

The final database query returned:

| Field | Final Value |
|---|---:|
| Order ID | 1500370 |
| Status | 5 (Declined) |
| Product Stock | 100 |

The stock remained `100` and did not increase to `101`.

This verified that running the recurring job again does not return the same order's stock a second time.

## 7. Result

Part 2 implementation and verification completed successfully.

The recurring Hangfire job automatically declines abandoned pending orders after 30 minutes, returns their product quantities to inventory, records order status history, and saves the changes through the existing Audit Trail system.

The test also confirmed that a previously declined order is not processed again when the job runs another time.

# Part 3 — Scheduled Cleanup, Daily Reports, and Notifications

## Part 3.1 — Refresh Token Cleanup

### Objective
Create a recurring Hangfire job that removes expired refresh tokens and old revoked tokens while preserving recently revoked tokens for refresh-token reuse detection.

### Implementation

Created `RefreshTokenCleanupJob` in `DeliveryPlatform.Api/Jobs`.

The job:
- Uses `IClockService.UtcNow` to get the current UTC time.
- Deletes refresh tokens whose expiration date is in the past.
- Deletes revoked refresh tokens only when they were revoked more than 7 days ago.
- Keeps recently revoked tokens to support refresh-token reuse detection.
- Logs the number of deleted tokens.

Registered the recurring job with Hangfire:

- Job ID: `refresh-token-cleanup`
- Schedule: `0 3 * * *`
- Time Zone: UTC
- Execution: Daily at 03:00 UTC.

### Testing

Inserted test records representing:
- An expired token.
- A token revoked more than 7 days ago.
- A recently revoked token.

Triggered the job manually from the Hangfire Dashboard.

**Result:**
- The expired token was deleted.
- The old revoked token was deleted.
- The recently revoked token was preserved.

The job completed successfully.

---

## Part 3.2 — Nightly Sales Report

### Objective
Generate a daily sales report for every store and persist the results in the database.

### Implementation

Created the `DailyReport` entity and its EF Core configuration.

Added a migration named:

`AddDailyReport`

The `DailyReport` table stores:
- Store ID.
- Report date.
- Order count.
- Total revenue.
- Top-selling product ID and name.
- Top-selling product quantity.

A unique index on `(StoreId, ReportDateUtc)` prevents duplicate reports for the same store and date.

Created `NightlySalesReportJob`.

The job:
1. Receives the report date in UTC.
2. Retrieves all stores.
3. Counts only orders with `Delivered` status.
4. Calculates total revenue using `Order.Total`.
5. Finds the top-selling product based on the total quantity sold.
6. Creates a report if one does not exist, or updates the existing report.
7. Saves the reports to the database.

The report job is scheduled through the orchestrator at:

- Job ID: `nightly-sales-report`
- Schedule: `0 2 * * *`
- Time Zone: UTC
- Execution: Daily at 02:00 UTC.

### Testing

Triggered the report workflow manually from the Hangfire Dashboard.

**Result:**
- The report job completed successfully.
- 50 store reports were saved for `2026-12-04`.
- The reports contained zero sales because the available order for that date had `Declined` status, which is excluded from the report.

The result matched the report's business rules.

---

## Part 3.3 — Notification Continuation

### Objective
Send each Partner their store's daily sales report after the report-generation job succeeds.

### Implementation

Created the notification abstraction:

`INotificationEngine`

Created `LogNotificationEngine` as its implementation.

This implementation simulates notifications by writing their recipient, subject, and message to the application logs. It does not send real emails.

Created `DailyReportNotificationJob`.

The job:
1. Receives the report date.
2. Retrieves the reports for that date.
3. Finds the Partner associated with each store.
4. Retrieves the Partner's email address.
5. Builds a notification containing the store's report.
6. Sends the notification through `INotificationEngine`.
7. Logs a warning when no Partner email is found.

Created `NightlySalesReportOrchestratorJob`.

The orchestrator:
1. Calculates yesterday's date using UTC.
2. Enqueues `NightlySalesReportJob`.
3. Attaches `DailyReportNotificationJob` using Hangfire's `ContinueJobWith`.
4. Runs the notification job only after the report job succeeds.

This ensures that the notification job is a real Hangfire continuation rather than an independent recurring job.

### Testing

Triggered `nightly-sales-report` manually from the Hangfire Dashboard.

Verified the following:

- The orchestrator completed successfully.
- The report-generation job completed successfully.
- `DailyReportNotificationJob` completed successfully as a continuation.
- Hangfire showed no failed jobs.
- Application logs contained `Notification Sent (Simulated)` entries.
- The logs included Partner email addresses, store names, report dates, order counts, and revenue.

**Result:** The continuation workflow worked successfully.

**Note:** Notifications are currently simulated through application logs. A real email or notification provider has not been integrated.

---

## Part 3 Summary

| Part | Result |
|---|---|
| 3.1 Refresh Token Cleanup | Completed and tested |
| 3.2 Nightly Sales Report | Completed and tested |
| 3.3 Notification Continuation | Completed and tested |
## Part 4 — Hangfire Retry Safety and Idempotency

### 4.1 Abandoned Orders Job — Retry Safety

**Objective:** Verify that retrying the abandoned orders job does not restore product stock more than once.

**Test Scenario:**
1. Created order `1500373` with one unit of product `160115`.
2. Updated its creation date to make it older than 30 minutes.
3. Triggered the Hangfire job.
4. The first attempt restored stock but encountered a simulated exception before saving the order changes.
5. Hangfire retried the job, and the second attempt completed successfully.

**Verified Results:**
- Hangfire RetryCount: `1`.
- Final order status: `Declined`.
- Final product stock: `100`.
- Exactly one automatic decline history entry was recorded.
- The failed attempt's database changes were rolled back.
- The test-only failure injection code was removed after testing.

**Implementation:**

Stock restoration, order status update, order status history, and audit changes are saved within the same Serializable database transaction. If an exception occurs before commit, the transaction is rolled back. A retry can then process the still-pending order safely. If the transaction has already committed, a retry finds the order no longer pending and skips it.

### 4.2 OTP SMS Job — Duplicate Execution Review

The current `LogSmsSender` implementation simulates SMS delivery by writing a log entry. If Hangfire retries a job after the log was written but before success was recorded, the same message may appear more than once in the logs.

No real SMS provider is currently integrated, so this does not result in duplicate external SMS delivery in the current implementation.

**Future consideration:** A real SMS provider should support an idempotency key or an equivalent delivery-deduplication mechanism to reduce duplicate messages during retries.

### 4.3 Refresh Token Cleanup Job — Repeated Execution Review

The cleanup job deletes refresh tokens that have expired or were revoked more than seven days ago.

Repeated execution is safe because deleted records are no longer available to be deleted again. Recently revoked tokens are preserved for the required reuse-detection period.

No code changes were required.

### 4.4 Nightly Sales Report Job — Repeated Execution Review

The report job searches for an existing report using `StoreId` and `ReportDateUtc`.

- If a report exists, its values are updated.
- If no report exists, a new report is created.
- The unique index on `(StoreId, ReportDateUtc)` prevents duplicate reports for the same store and date.

Repeated sequential execution does not create additional reports.

**Concurrency consideration:** Two simultaneous executions could both fail to find an existing report before either inserts it. The unique index prevents duplicate rows, but one execution may fail with a unique-constraint violation. Concurrent execution handling was not separately tested.

### Part 4 Summary

| Job | Review Result |
|---|---|
| Abandoned Orders | Retry tested successfully; stock restored exactly once |
| OTP SMS | Duplicate log entries are possible on retry; no real SMS provider is integrated |
| Refresh Token Cleanup | Safe for repeated execution |
| Nightly Sales Report | Safe for sequential repeated execution; concurrent insert race is protected by a unique index |
## Part 5 — BackgroundService vs Hangfire

### 5.1 Status Heartbeat BackgroundService

**Objective:** Build a continuously running service that logs the number of orders in each active status every 60 seconds.

**Implementation:**

Created `StatusHeartbeatService`, which inherits from .NET `BackgroundService`.

The service:
- Uses `PeriodicTimer` to execute every 60 seconds.
- Creates a new dependency injection scope for each execution.
- Queries the database and groups orders by status.
- Counts only `Pending`, `Accepted`, `Preparing`, and `OutForDelivery`.
- Logs all four counts in one information-level log entry.
- Uses the stopping cancellation token for graceful shutdown.

Registered the service using:

`builder.Services.AddHostedService<StatusHeartbeatService>();`

**Test Results:**

The service started automatically with the API and successfully logged:

```text
Order Status Heartbeat: Pending=0, Accepted=5980, Preparing=5991, OutForDelivery=3077
```

The heartbeat appeared approximately 60 seconds after application startup.

### 5.2 Choosing Between BackgroundService and Hangfire

A `BackgroundService` runs inside the application's process and memory. It starts with the application, stops with it, and does not automatically persist work or retry failed executions. Each application instance runs its own copy.

Hangfire persists background jobs in SQL Server. Jobs survive application restarts, support automatic retries, and use shared persistent storage across application instances.

| # | Task | Recommended Tool | Deciding Factor |
|---|---|---|---|
| 1 | Send OTP immediately after request-OTP | Hangfire | The SMS operation is a separate background job and may need retries if delivery fails. |
| 2 | Generate nightly per-store sales reports | Hangfire | A scheduled job that should survive application restarts and support retries. |
| 3 | Log the status heartbeat every 60 seconds | BackgroundService | A continuous, lightweight monitoring loop that does not need persistent job storage or retries. |
| 4 | Decline abandoned Pending orders every 5 minutes | Hangfire | A recurring scheduled operation that must survive restarts and support retries. |
| 5 | Retry a failed payment capture with backoff for up to one day | Hangfire | Requires persistent delayed retries, backoff, and a defined retry period. |
| 6 | Continuously drain an in-memory queue of incoming events | BackgroundService | A continuous consumer loop that processes in-memory events as they arrive. |

**Important:** An in-memory queue is not durable. Events still waiting in that queue can be lost if the application stops. If event durability is required, a persistent queue or messaging system should be considered.

### Part 5 Summary

The choice depends on the nature of the work:

- Use `BackgroundService` for continuous, lightweight loops tied to the application's lifetime.
- Use Hangfire for scheduled or one-off background jobs that need persistence and retry support.


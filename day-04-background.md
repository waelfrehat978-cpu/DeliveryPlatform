# Day 4 — Background Work

## Part 0 — Hangfire Setup and Dashboard

### Objective

Configure Hangfire with SQL Server storage, start the Hangfire Server, and protect the Dashboard using the existing JWT authentication and Admin role.

### Implementation

Installed the Hangfire packages in `DeliveryPlatform.Api`:

- `Hangfire.AspNetCore` — 1.8.25
- `Hangfire.SqlServer` — 1.8.25

Configured Hangfire to use the existing `DefaultConnection` connection string. Hangfire creates and manages its own SQL Server tables, so no Entity Framework migration is required for its storage.

The Dashboard is available at:

`/hangfire`

Created `AdminDashboardAuthorizationFilter`, implementing `IDashboardAuthorizationFilter`. It allows access only when the request is authenticated and the user's role is `Admin`.

The Dashboard uses the existing JWT authentication system. The JWT Bearer configuration reads the Dashboard access token from this cookie for requests under `/hangfire`:

`DeliveryPlatform.Hangfire.AccessToken`

The cookie is configured as `HttpOnly`, `Secure`, `SameSite=Strict`, with the path `/hangfire`.

### Dashboard session endpoints

Added two endpoints to `AuthController`:

- `POST /api/v1/auth/hangfire-session`
  - Requires Admin authorization.
  - Uses the existing Bearer access token.
  - Creates the Dashboard cookie.

- `POST /api/v1/auth/hangfire-logout`
  - Requires Admin authorization.
  - Deletes the Dashboard cookie.

There is no separate Hangfire login system.

### Verification

| Test | Expected result | Observed result |
|---|---|---|
| Application build | Successful | Successful |
| Hangfire SQL installation | Tables created | Successful |
| Hangfire Server startup | Server running | Successful |
| Admin creates Dashboard session | 200 OK | 200 OK |
| Partner attempts to create session | 403 Forbidden | 403 Forbidden |
| Admin opens Dashboard through Postman | Dashboard HTML | Successful |
| Admin opens Dashboard in Chrome | Dashboard visible | Successful |

The Dashboard showed Hangfire 1.8.25, SQL Server storage using `DeliveryPlatformDB`, schema version 9, and a running server.

### Part 0, Step 11 — Three attempts

The three attempts and their observed results must be recorded here:

| Attempt | What was tried | Observed result |
|---|---|---|
| 1 | [Add the first attempt] | [Add its actual result] |
| 2 | [Add the second attempt] | [Add its actual result] |
| 3 | [Add the third attempt] | [Add its actual result] |

### Result

Hangfire is configured with SQL Server storage, its Server is running, and the Dashboard is protected by the existing JWT authentication and Admin role authorization.

---

## Part 1 — Fire-and-Forget OTP SMS

### Objective

Move OTP SMS sending out of the HTTP request execution flow and run it as a Hangfire background job.

### Implementation

The OTP service saves the OTP record and enqueues a background job instead of waiting for the SMS sender to finish.

The design uses the interface `IOtpSmsJobQueue` in the Service project. The Hangfire implementation, `OtpSmsJobQueue`, is located in the Api project and uses Hangfire's `IBackgroundJobClient`.

This keeps the Service project independent of Hangfire.

The job receives the OTP row ID rather than the phone number and OTP message. It loads the OTP record and checks whether the code is used or expired before sending it.

`LogSmsSender` simulates SMS delivery by writing the message to application logs. A real SMS provider is not integrated.

### Verification

- The OTP request returned HTTP 200.
- The OTP was saved in the database.
- The SMS job appeared in Hangfire Dashboard.
- The job completed with the `Succeeded` state.
- The application log showed the simulated SMS message.

### Trade-off

Fire-and-forget improves API responsiveness because the HTTP request does not wait for SMS delivery. However, HTTP 200 confirms that the request was accepted; it does not guarantee that the customer has already received the message.

Hangfire may retry a failed job. With an external SMS provider, a failure after sending but before recording success could cause a duplicate message. A real provider should support an idempotency mechanism.

### Result

OTP SMS sending runs as a background job through the `IOtpSmsJobQueue` abstraction. Hangfire-specific code remains in the Api project.

---

## Part 2 — Automatically Decline Abandoned Pending Orders

### Objective

Automatically decline non-deleted orders that remain in `Pending` status for more than 30 minutes.

The recurring job runs every five minutes.

### Implementation

Added `DeclineAbandonedPendingOrdersAsync` to `IOrderService` and implemented it in `OrderService`.

The method:

1. Calculates the cutoff using `IClockService`.
2. Finds eligible Pending orders.
3. Rechecks each order's status before processing it.
4. Uses a `Serializable` transaction for each order.
5. Restores the ordered quantities to product stock.
6. Changes the order status to `Declined`.
7. Adds an `OrderStatusHistory` record.
8. Saves changes through the existing Audit Scope.
9. Clears the EF Core Change Tracker after processing.

The recurring Hangfire job is `DeclineAbandonedOrdersJob`.

Its recurring job ID is `decline-abandoned-orders`, and its cron expression is:

`*/5 * * * *`

This runs the job every five minutes.

### Shared status-change logic

The decline rules are shared through `ApplyStatusChangeAsync`. Both `UpdateOrderStatusAsync` and the abandoned-order job use the same method for stock restoration, status changes, and history creation.

This avoids maintaining two separate copies of the same business rules.

### What `UpdateOrderStatusAsync` locks and for how long

`UpdateOrderStatusAsync` starts a database transaction with `IsolationLevel.Serializable` and loads the order with its `OrderLines`.

There is no explicit `sp_getapplock` or explicit SQL lock hint in this method. The database applies the locks required by the Serializable isolation level to protect the transaction's reads and writes. Depending on the query and execution plan, these can include shared locks and key-range locks for reads, and update or exclusive locks for modified rows.

The important point is that the transaction's locks are held until the transaction ends: they are released when `CommitAsync` succeeds or when the transaction is rolled back. They are not held indefinitely after the method finishes.

### Audit Trail

The job runs automatically and has no logged-in user. The existing Audit Trail records its changes with a `NULL` `UserId`.

No fake Admin or System user is created.

The audited changes include:

- The order status change.
- The product stock quantity change.

### Verification

An earlier test used order `1500370`, product `160115`, store `267`, quantity `1`, and initial stock `99`.

After the job ran:

- The order changed from Pending to Declined.
- Product stock changed from 99 to 100.
- An order status history row was created.
- Audit records were created for the order and product changes.
- The audit records had a `NULL` `UserId`.

Running the job again did not restore the same stock a second time. The final stock remained 100.

### Result

The recurring job declines abandoned Pending orders, restores stock, records status history, and writes audit records. The transaction keeps the related database changes together.

---

## Part 3 — Scheduled Cleanup, Daily Reports, and Notifications

### Part 3.1 — Refresh Token Cleanup

Created `RefreshTokenCleanupJob` in `DeliveryPlatform.Api/Jobs`.

The job uses `IClockService` and deletes refresh-token rows only after they have passed the required retention period.

Recently expired or revoked tokens are retained for seven days after expiration so that the refresh-token reuse logic can still detect reuse.

The recurring job is registered as:

- Job ID: `refresh-token-cleanup`
- Cron expression: `0 3 * * *`
- Time zone: UTC
- Schedule: Daily at 03:00 UTC

The job logs the number of deleted tokens.

### Part 3.2 — Nightly Sales Report

Created the `DailyReport` entity and its EF Core configuration.

The table stores:

- Store ID.
- Report date.
- Order count.
- Total revenue.
- Top-selling product ID and name.
- Top-selling product quantity.

A unique index on `(StoreId, ReportDate)` prevents duplicate reports for the same store and date.

Created `NightlySalesReportJob`. It retrieves stores, calculates each store's report for the requested day, and creates or updates the corresponding report.

The report uses the Amman calendar through `AmmanCalendar`, so the report and store dashboard use the same day boundaries.

The orchestrator schedules the report workflow daily at 02:00 UTC using the `nightly-sales-report` recurring job.

### Part 3.3 — Notification Continuation

Created `INotificationEngine` and its implementation `LogNotificationEngine`.

The implementation simulates notifications by writing the recipient, subject, and message to application logs. It does not send real emails.

Created `DailyReportNotificationJob`, which:

1. Retrieves reports for the requested date.
2. Finds the Partner associated with each store.
3. Gets the Partner's email address.
4. Builds the report notification.
5. Sends it through `INotificationEngine`.

Created `NightlySalesReportOrchestratorJob`. It enqueues the report job and attaches the notification job as a Hangfire continuation. The notification job runs only after the report job succeeds.

### Verification

The report workflow completed successfully:

- The orchestrator succeeded.
- The report-generation job succeeded.
- The notification continuation succeeded.
- The logs contained simulated notification entries.

For the report date `2026-12-12`, the database contained 50 store reports.

### Result

The cleanup, report generation, and notification continuation are scheduled or chained through Hangfire. Notifications remain simulated through application logs.

---

## Part 4 — Hangfire Retry Safety and Idempotency

### Part 4.1 — Abandoned Orders Job: Before the Transaction Fix

The first test demonstrated why stock restoration and order status changes must be saved together.

Test order: `1500382`

- Product: `160003`
- Ordered quantity: `2`
- Initial stock: `48`

For this test only, the transaction was removed and the operation was split into two saves:

1. Save the stock restoration.
2. Save the order status and history.

A forced exception was placed between the two saves. Hangfire retried the job. Because the first stock update had already been committed, the retry restored the stock again.

**Observed final stock: 52.**

This demonstrated that separate saves without a transaction can restore the same stock twice after a retry.

### Part 4.2 — Abandoned Orders Job: After the Transaction Fix

The second test used order `1500384`.

- Product: `160003`
- Ordered quantity: `2`
- Initial stock before placing the order: `50`
- Stock after placing the order: `48`

The order was made older than 30 minutes. The operation was then run with the Serializable transaction around the database changes and a temporary forced exception inside the transaction.

Hangfire retried the failed execution.

**Observed results:**

- Hangfire RetryCount: `1`.
- The first attempt failed with the temporary test exception.
- The transaction rolled back the stock and order changes.
- The retry completed successfully.
- Final order status: `Declined` (5).
- Final product stock: `50`.
- Exactly one automatic decline history row was recorded.

The history contained the original order-created row and one automatic decline row. The temporary exception and test-only code were removed after verification.

**Conclusion:** The transaction prevents the stock restoration from being committed separately from the order status and history. A retry can safely process the still-Pending order.

### Part 4.3 — Daily Report Notification: Repeated Execution

Added nullable `NotificationSentAtUtc` to `DailyReport`.

The notification job selects only reports whose `NotificationSentAtUtc` is `NULL`. After sending a notification, it records the current UTC time.

The migration `AddDailyReportNotificationSentAtUtc` was applied successfully.

### Verification

For report date `2026-12-12`:

| Execution | Notifications sent |
|---|---:|
| First execution | 50 |
| Second execution | 0 |

The logs confirmed:

```text
Daily report notifications completed for 12/12/2026 00:00:00. Notifications sent: 50
Daily report notifications completed for 12/12/2026 00:00:00. Notifications sent: 0
```

The database contained 50 reports, and all 50 had a non-null `NotificationSentAtUtc`.

**Conclusion:** Sequential executions do not send the same report notifications again after the timestamp has been recorded.

This test proves sequential duplicate prevention. It does not prove protection against two concurrent notification executions or a crash after an external send but before the timestamp is saved.

### Part 4 Summary

| Job | Result |
|---|---|
| Abandoned-order job before transaction fix | Retry restored stock twice; final stock was 52 |
| Abandoned-order job after transaction fix | Retry completed safely; final stock was 50 with one decline history row |
| Daily report notification | First execution sent 50; second execution sent 0 |

---

## Part 5 — BackgroundService vs. Hangfire

### Part 5.1 — Status Heartbeat BackgroundService

Created `StatusHeartbeatService`, which inherits from .NET `BackgroundService`.

The service:

- Uses `PeriodicTimer` to run every 60 seconds.
- Creates a dependency injection scope for each execution.
- Queries orders grouped by status.
- Counts `Pending`, `Accepted`, `Preparing`, and `OutForDelivery`.
- Logs the four counts.
- Uses the stopping cancellation token for graceful shutdown.

Registered it using:

```csharp
builder.Services.AddHostedService<StatusHeartbeatService>();
```

### Verification

The service started automatically with the API and logged the order counts approximately every 60 seconds.

An observed log entry was:

```text
Order Status Heartbeat: Pending=0, Accepted=5980, Preparing=5991, OutForDelivery=3077
```

### Part 5.2 — Choosing Between BackgroundService and Hangfire

A `BackgroundService` runs inside the application's process and memory. It starts with the application and stops with it. It does not automatically persist work or retry failed executions. Each application instance runs its own copy.

Hangfire persists background jobs in SQL Server. Jobs survive application restarts, support automatic retries, and use shared persistent storage across application instances.

| # | Task | Recommended tool | Reason |
|---|---|---|---|
| 1 | Send OTP after an OTP request | Hangfire | A separate background operation that may need retries |
| 2 | Generate nightly per-store sales reports | Hangfire | A scheduled operation that should survive restarts |
| 3 | Log the status heartbeat every 60 seconds | BackgroundService | A continuous lightweight monitoring loop |
| 4 | Decline abandoned Pending orders every 5 minutes | Hangfire | A recurring operation that needs persistence and retries |
| 5 | Retry a failed payment capture with backoff for up to one day | Hangfire | Requires persistent delayed retries and backoff |
| 6 | Continuously drain an in-memory queue of incoming events | BackgroundService | A continuous consumer loop for events arriving in memory |

An in-memory queue is not durable. Events still waiting in that queue can be lost if the application stops. If event durability is required, a persistent queue or messaging system is needed.

### Result

Use `BackgroundService` for continuous lightweight loops tied to the application's lifetime. Use Hangfire for scheduled or one-off jobs that need persistent storage and retry support.

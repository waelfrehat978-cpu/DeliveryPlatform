# Day 4 — Background Processing

## 1. Hangfire Job Types

During Day 4, several Hangfire job patterns were implemented.

### 1.1 Fire-and-Forget

A fire-and-forget job is queued for background execution without blocking the original HTTP request until the job finishes.

**Implemented task: OTP SMS delivery**

- The OTP service saves the OTP record first.
- It then queues an SMS job through `IOtpSmsJobQueue`.
- Hangfire executes `ISmsSender.SendAsync` in the background.
- The current `LogSmsSender` simulates SMS delivery by writing to application logs.

This keeps SMS processing separate from the OTP request.

### 1.2 Recurring Jobs

Recurring jobs execute automatically according to a cron expression.

Three recurring jobs were registered:

| Job | Cron Expression | Purpose |
|---|---|---|
| `decline-abandoned-orders` | `*/5 * * * *` | Declines abandoned Pending orders and restores stock |
| `nightly-sales-report` | `0 2 * * *` | Starts the nightly sales report workflow |
| `refresh-token-cleanup` | `0 3 * * *` | Deletes expired and old revoked refresh tokens |

### 1.3 Scheduled Job Execution

The nightly sales report workflow uses an orchestrator job.

`NightlySalesReportOrchestratorJob` calculates yesterday's UTC date and enqueues `NightlySalesReportJob` with that date.

The report job generates one report per store and saves the results in `DailyReports`.

### 1.4 Continuation Jobs

A continuation runs after another Hangfire job completes successfully.

**Implemented task: Daily report notifications**

- The orchestrator enqueues `NightlySalesReportJob`.
- It registers `DailyReportNotificationJob` as a continuation.
- The notification job runs after the report job succeeds.
- It finds each store's Partner and sends the report through `INotificationEngine`.
- The current `LogNotificationEngine` simulates notification delivery through application logs.

The notification job is therefore separate from the report-generation job.

**Note:** No standalone delayed `BackgroundJob.Schedule` operation was implemented. The report workflow uses an enqueued job followed by a continuation.

## 2. Cron Expressions and Timezones

All recurring jobs use UTC.

| Cron Expression | Plain-English Meaning | Timezone |
|---|---|---|
| `*/5 * * * *` | Every 5 minutes | UTC |
| `0 2 * * *` | Every day at 02:00 AM | UTC |
| `0 3 * * *` | Every day at 03:00 AM | UTC |

The UTC timezone avoids ambiguity caused by local timezone differences.

## 3. Hangfire Dashboard Security

The Hangfire Dashboard is available at:

`/hangfire`

It is protected using `AdminDashboardAuthorizationFilter`, which allows only authenticated Admin users.

Additional security measures:

- Admin authentication is required to access the dashboard.
- An Admin-only endpoint, `POST /api/v1/auth/hangfire-session`, creates the dashboard authentication cookie from the existing Bearer token.
- The cookie is HttpOnly, Secure, and uses SameSite Strict.
- The cookie path is restricted to `/hangfire`.
- An Admin-only logout endpoint removes the dashboard cookie.
- Partner users are not authorized to access the dashboard.

### Why an Open Dashboard Is Dangerous

An unprotected Hangfire Dashboard can expose sensitive job information and allow unauthorized users to interact with background processing.

Depending on the available dashboard permissions, an attacker could inspect job details, trigger jobs, delete jobs, or interfere with background operations.

This could affect order processing, notifications, reports, and other business operations.

Therefore, the dashboard must be protected by authentication and authorization.

## 4. Retry Safety and Idempotency

### 4.1 The Double-Restock Problem

The abandoned orders job restores product stock when an old Pending order is automatically declined.

A dangerous implementation would:

1. Restore product stock.
2. Fail before updating the order status.
3. Let Hangfire retry the job.
4. Restore the same stock again.

This could increase inventory incorrectly.

**In this project, the tested failure scenario was a double-restock problem, not a financial refund.**

### 4.2 How the Problem Was Fixed

The following operations are executed inside one Serializable database transaction:

- Restore product stock.
- Change the order status to `Declined`.
- Add an `OrderStatusHistory` entry.
- Save the changes.
- Commit the transaction.

If an exception occurs before the transaction commits, all database changes are rolled back.

When Hangfire retries the job, the order is still Pending, so the operation can be safely attempted again.

If the transaction has already committed, a retry finds that the order is no longer Pending and skips it.

### 4.3 Actual Retry Test

Test order: `1500373`

Product: `160115`

The test deliberately injected an exception after stock restoration but before saving the order changes.

**Verified results:**

- The first attempt failed with the simulated exception.
- Hangfire retried the job.
- RetryCount was `1`.
- The second attempt succeeded.
- Final order status was `Declined`.
- Final product stock was `100`.
- Exactly one automatic decline history entry existed.
- The test-only failure injection code was removed after the test.

This demonstrated that the transaction prevents partial stock restoration from being committed.

### 4.4 Other Jobs and Duplicate Execution

**OTP SMS**

The current sender only logs messages. A Hangfire retry can produce duplicate log entries. A real SMS provider should support an idempotency mechanism to reduce duplicate external deliveries.

**Refresh Token Cleanup**

Repeated execution is safe because already deleted tokens cannot be deleted again. Recently revoked tokens are preserved for the seven-day reuse-detection period.

**Nightly Sales Reports**

The job updates an existing report for the same store and date instead of creating another one.

A unique index on `(StoreId, ReportDateUtc)` prevents duplicate report rows. Simultaneous execution can still cause one insertion attempt to fail with a unique-constraint violation.

## 5. BackgroundService vs Hangfire

A `BackgroundService` runs inside the application's process and memory. It starts with the application and stops when the application stops. It does not automatically persist work or retry failed operations.

Hangfire stores jobs in SQL Server. Jobs survive application restarts and support automatic retries and shared persistent storage across application instances.

### Decisions for the Six Scenarios

| # | Scenario | Choice | Deciding Factor |
|---|---|---|---|
| 1 | Send OTP immediately after request-OTP | Hangfire | Background execution and retry support |
| 2 | Generate nightly per-store sales reports | Hangfire | Scheduled execution and persistence |
| 3 | Log order status heartbeat every 60 seconds | BackgroundService | Continuous lightweight monitoring loop |
| 4 | Decline abandoned Pending orders every 5 minutes | Hangfire | Recurring schedule and retry support |
| 5 | Retry failed payment capture with backoff for up to one day | Hangfire | Persistent delayed retries and a defined retry period |
| 6 | Continuously drain an in-memory queue of incoming events | BackgroundService | Continuous event-consumer loop |

**Important:** An in-memory queue is not durable. Events waiting in memory can be lost if the application stops. A persistent messaging system is more appropriate when event durability is required.

## 6. Hardest Part of the Day

The hardest part was making the abandoned orders job safe when Hangfire retries a failed execution.

The challenge was understanding that restoring stock and changing the order status must be treated as one atomic database operation.

A failure between these operations could otherwise cause the same stock to be restored more than once.

I worked through this by:

1. Using a Serializable database transaction for each order.
2. Rechecking that the order was still Pending inside the transaction.
3. Saving stock restoration and order status changes together.
4. Injecting a deliberate failure to test the rollback behavior.
5. Verifying that Hangfire retried the job successfully.
6. Checking the final stock quantity and order history in SQL Server.
7. Removing the test-only failure injection code.

The final test confirmed that stock was restored exactly once, even though the first attempt failed.

## Final Summary

Day 4 introduced reliable background processing using Hangfire and .NET BackgroundService.

The project now includes:

- Background OTP SMS processing.
- Recurring abandoned-order processing.
- Refresh token cleanup.
- Nightly per-store sales reports.
- Continuation-based report notifications.
- A secured Hangfire Dashboard.
- Retry-safe stock restoration.
- A 60-second order status heartbeat.

These implementations demonstrate when to use persistent background jobs and when a continuously running hosted service is more appropriate.
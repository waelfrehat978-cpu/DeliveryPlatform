# Day 3 – Concurrency

## Part 0 – Load Tester

### Purpose

Create a standalone Console application that sends concurrent HTTP requests to the DeliveryPlatform API and records the results.

### Project

- Project: `DeliveryPlatform.LoadTester`
- Target Framework: `.NET 10`
- Request Method: `POST`
- Endpoint: `/api/v1/orders`
- Authentication: Customer JWT
- Concurrent Request Count: 50

### Implementation

The Load Tester uses `HttpClient` to send requests to the API.

A `TaskCompletionSource` gate is used to release the prepared tasks together, allowing the requests to start concurrently.

The application records:

- HTTP status code for each request
- Request duration
- Failed request details
- Total successful and failed requests
- Total execution time

The Load Tester communicates with the API through HTTP and does not reference the API, Service, or Data projects.

### Test 1 – Single Order Request

This test measures the time required to send and complete one order request.

- Total requests: 1
- Successful requests: [record actual count]
- Failed requests: [record actual count]
- Total time: [record actual time in ms]

### Test 2 – 50 Concurrent Order Requests

This test sends 50 order requests concurrently using the Load Tester.

- Total requests: 50
- Successful (2xx): 50
- Failed: 0
- Total time: 4053 ms

### Database Verification

The database was checked after the 50-request test.

- Orders created: 50
- Distinct orders: 50
- Order lines: 50
- Orders with lines: 50

The database results matched the successful request count.

### Observation

The single-request test provides a baseline for the time required to complete one order request.

The 50-request test completed in 4053 ms, with all 50 requests succeeding.

Comparing the single-request duration with the total duration of 50 concurrent requests shows how the API handles concurrent load. The total time for 50 requests was not 50 times the single-request duration because the requests were started concurrently rather than sequentially.

A deadlock (SQL Server Error 1205) had occurred during an earlier concurrent test run. The successful run does not prove that the deadlock issue has been permanently resolved.

---

## Part 1 – Last Item Sold Multiple Times

The stock concurrency test was documented in `docs/day-03-incidents.md` under Part 1.

The test sent 50 concurrent order requests for a product with stock quantity 1.

The result was:

- 1 successful order
- 49 rejected requests with HTTP 422
- Final stock quantity: 0
- Exactly one order created

The existing transaction and SQL Server `UPDLOCK` mechanism prevented the last item from being sold more than once.

---

## Part 2 – Two Orders, One Counter Number

The order-code counter concurrency test was documented in `docs/day-03-incidents.md` under Part 2.

The test sent 100 concurrent order requests.

The result was:

- 100 successful orders
- 0 failed requests
- 100 distinct counters
- 100 distinct order codes

The counters were sequential from `158` through `257`.

SQL Server database sequence allocation provided distinct counter values for the concurrent requests.

---

## Part 3 – OTP Concurrency Vulnerabilities

The OTP concurrency tests and their results were documented in `docs/day-03-incidents.md` under Part 3.

The post-fix tests confirmed:

- 50 concurrent incorrect OTP requests were rejected.
- The wrong-attempt counter stopped at the configured maximum of 5.
- The OTP remained unused after incorrect attempts.
- 50 concurrent correct OTP requests resulted in exactly one successful verification.
- The successfully verified OTP was marked as used.

The OTP service uses atomic database updates to protect the wrong-attempt counter and OTP consumption.

---

## Part 4 – Concurrent Refresh Token Rotation

The refresh-token concurrency tests were documented in `docs/day-03-incidents.md` under Part 4.

The post-fix concurrent test confirmed:

- Two requests used the same refresh token.
- Exactly one request succeeded.
- The other request returned HTTP 401.
- The winning replacement token remained valid.

A later reuse attempt with the old refresh token triggered refresh-token family revocation.

The refresh-token service uses an atomic conditional update to ensure that only one request can claim and rotate the old token.

---

## Part 5 – Duplicate Order Creation (Idempotency)

The idempotency tests and implementation were documented in `docs/day-03-incidents.md` under Part 5.

The post-fix tests confirmed:

- Repeated requests from the same customer using the same idempotency key returned the original order.
- Different customers could use the same key independently.
- Requests without an idempotency key remained supported.

The implementation uses a customer-scoped idempotency key, a unique filtered index, and SQL Server application locking.

---

## Part 6 – Two Orders Waiting for Each Other

The deadlock investigation was documented in `docs/day-03-incidents.md` under Part 6.

Two customers submitted orders containing the same products in opposite item order.

The LoadTester sent 20 concurrent pairs, for a total of 40 requests.

The tests completed with:

- 40 successful orders
- 0 failed orders
- No SQL Server deadlock error 1205 observed

The order service processes product stock updates in ascending ProductId order to maintain a consistent lock acquisition order.

---

## Part 7 – Concurrency Concepts Review

### Concurrency

Concurrency means multiple operations make progress during overlapping periods of time.

In this project, multiple customers can submit orders at the same time.

### Race Condition

A race condition happens when the result depends on the timing or order of concurrent operations.

For example, two order requests may read the same product stock before either request updates it.

### Check-Then-Act

Check-then-act means checking a condition and then performing an operation based on that check.

If the check and the action are not protected atomically, another request may change the data between them.

### Lost Update

A lost update occurs when concurrent requests update the same value and one update overwrites another.

For example, two requests read stock quantity 10. Each calculates a new quantity of 9. If both save 9, one decrement is lost.

### Transactions

A transaction groups database operations into one unit of work.

If the operation succeeds, the transaction commits. If it fails, the transaction can roll back its changes.

A transaction helps preserve consistency, but a transaction alone does not automatically prevent every concurrency race.

### Isolation

Isolation controls how concurrent transactions interact with each other's data.

The appropriate isolation level and locking strategy depend on the operation and the consistency requirements.

### Optimistic and Pessimistic Concurrency

Optimistic concurrency detects conflicting updates, often using a concurrency token or version value.

Pessimistic concurrency uses locks to prevent other transactions from modifying or accessing data in conflicting ways while the operation is in progress.

### Atomic Database Updates

An atomic update performs a database change as one indivisible operation.

For example, a conditional stock update can decrement stock only when sufficient quantity remains.

### Unique Constraints

A unique constraint or unique index prevents duplicate values from being stored for the indexed key.

In this project, unique indexes help protect order codes and customer idempotency keys.

### Idempotency

An operation is idempotent when repeating the same logical request produces the same result rather than creating additional effects.

The order endpoint uses an idempotency key so that retrying the same customer's order request returns the original order.

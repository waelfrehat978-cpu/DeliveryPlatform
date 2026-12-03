# Day 3 — Concurrency Incidents

This document records the concurrency incidents investigated during Day 3, including the experiments, observed results, root causes, fixes, and verification.

---

## Part 1 — Last Item Sold Multiple Times

### 1. Experiment

**Endpoint:** `POST /api/v1/orders`

**Product:** Awesome Cotton Chair 19  
**Product ID:** `160021`  
**Store ID:** `273`  
**Initial stock:** `1`

The product stock was set to 1 before running the concurrent order test.

Using the `DeliveryPlatform.LoadTester` console application, 50 concurrent order requests were sent. Each request attempted to purchase quantity 1 of product `160021`.

### 2. Expected

Only one request should successfully purchase the last available item.

The remaining requests should be rejected because the product stock becomes 0 after the successful order.

### 3. Observed

The load test returned:

| Result | Count |
|---|---:|
| Total requests | 50 |
| Successful requests (2xx) | 1 |
| Failed requests | 49 |
| HTTP 422 responses | 49 |

The requests that could not purchase the product were rejected with HTTP 422 because the available stock was insufficient.

After the test, the database was checked.

**Product stock:**

| Product ID | Stock Quantity |
|---|---:|
| 160021 | 0 |

**Order created by the test:**

| Order ID | Customer ID | Product ID | Quantity |
|---|---:|---:|---:|
| 1500157 | 120004 | 160021 | 1 |

Exactly one order was created for the test, and only one item was sold.

### 4. Why

#### Root cause

The original risk was a check-then-act race condition.

Two requests could read the same stock quantity before either request updated the database.

For example, if the stock was 1:

| Request A | Request B |
|---|---|
| Reads stock quantity 1. | Reads stock quantity 1 before A updates it. |
| Checks that 1 item is available. | Checks that 1 item is available. |
| Proceeds with the order. | Also proceeds with the order using the stale stock value. |
| Decreases stock and saves. | Attempts to decrease stock based on the earlier read. |

Without appropriate locking, both requests could believe they were purchasing the last available item. This could lead to overselling or conflicting stock updates.

The stock check and stock decrement therefore need to be protected by a transaction and an appropriate database lock.

### 5. Fix

The `OrderService` implementation uses a database transaction and SQL Server's `UPDLOCK` when reading the product row.

This lock prevents concurrent transactions from simultaneously proceeding with the same stock value.

After the first transaction purchases the item and commits, the remaining requests read the updated stock quantity of 0 and are rejected by the insufficient-stock business rule.

No additional code change was required for this test because the existing locking mechanism already prevented overselling.

### 6. Proof

The concurrent test and database verification confirmed the expected behavior:

- 50 concurrent requests were sent.
- Exactly 1 order succeeded.
- 49 requests were rejected with HTTP 422.
- Stock decreased from 1 to 0.
- Exactly one order was created.
- No overselling occurred.

**Conclusion:** The last available item was sold only once. The existing transaction and `UPDLOCK` mechanism successfully protected the product stock during this concurrent test.

---

## Part 2 — Two Orders, One Counter Number

### 1. Experiment

**Product ID:** `160021`  
**Store ID:** `273`  
**Initial stock:** `1000`

Five customers were used. Each customer used their own authentication token and delivery address.

Five order requests were sent concurrently in each batch, for a total of 20 batches.

Total order requests: 100.

### 2. Expected

Every successfully created order should receive a distinct order-code counter.

Concurrent requests should not generate duplicate counters or duplicate order codes.

### 3. Observed

The test results were:

| Result | Count |
|---|---:|
| Total requests | 100 |
| Successful requests | 100 |
| Failed requests | 0 |
| Server errors (5xx) | 0 |
| Total test time | Approximately 4974 ms |

### 4. Why

The order-code counter is generated using a database sequence.

SQL Server allocates sequence values independently and atomically. When two concurrent requests ask for the next sequence value, SQL Server assigns a different value to each request.

| Request A | Request B |
|---|---|
| Requests the next sequence value. | Requests the next sequence value concurrently. |
| SQL Server allocates a sequence value to Request A. | SQL Server allocates a different sequence value to Request B. |
| Uses its allocated value to build the order code. | Uses its own allocated value to build the order code. |

Because sequence values are allocated by SQL Server, two concurrent requests do not receive the same allocated sequence value.

Sequence values may contain gaps if a value is allocated but the order is not saved. A sequence guarantees distinct allocated values, not gap-free numbering.

The test confirmed that 100 concurrent order requests received 100 distinct counters, from `158` through `257`.

This test does not verify counter rollover from `999` to `000` or duplicate `OrderCode` collision handling.

### 5. Fix

The order-code generation uses a database sequence to allocate counter values safely under concurrent order creation.

The implementation produced distinct counters for the 100 successful requests.

A separate duplicate order-code collision test is required to verify that a duplicate `OrderCode` unique-index violation is handled gracefully by generating a new code and retrying the save.

### 6. Proof

Verified orders had IDs from `1500158` to `1500257`.

| Check | Result |
|---|---:|
| Total orders | 100 |
| Distinct counters | 100 |
| Distinct order codes | 100 |
| Duplicate counters | 0 rows |

The last three digits of the order codes were sequential from `158` through `257`, with no duplicate counters in this test.

**Conclusion:** The concurrent test successfully created 100 orders with distinct order-code counters and no duplicate order codes.

---

## Part 3 — OTP Concurrency Vulnerabilities

### 1. Experiment

**Endpoint:** `POST /api/v1/auth/verify-otp`

The request body contained the phone number and OTP code:

```json
{
  "phoneNumber": "0790100005",
  "code": "123456"
}
```

The configured maximum number of wrong attempts was 5.

The tests used the `DeliveryPlatform.LoadTester` console application to send 50 concurrent requests.

Two experiments were performed:

1. 50 concurrent requests using an incorrect OTP.
2. 50 concurrent requests using the correct OTP.

### 2. Expected

For wrong OTP attempts:

- All incorrect codes should be rejected.
- The wrong-attempt counter should not exceed 5.
- The OTP should remain unused.

For correct OTP attempts:

- Only one request should successfully verify the OTP.
- The remaining requests should be rejected.
- The OTP should be marked as used and could not be consumed again.

### 3. Observed

#### Experiment 1 — Wrong OTP Concurrency

A new OTP was requested for phone number `0790100005`.

Before the test, the database record was verified:

| OTP ID | Wrong Attempts | Is Used |
|---|---:|---:|
| 33 | 0 | 0 |

The load tester sent 50 concurrent verification requests using an incorrect OTP code.

The load test returned:

| Result | Count |
|---|---:|
| Total requests | 50 |
| HTTP 200 responses | 0 |
| HTTP 401 responses | 50 |
| Other failures | 0 |

After the test, the database record was checked:

| OTP ID | Wrong Attempts | Is Used |
|---|---:|---:|
| 33 | 5 | 0 |

#### Experiment 2 — Correct OTP Concurrency

A new OTP was requested for phone number `0790100005`.

The load tester sent 50 concurrent verification requests using the correct OTP code.

The test was performed against a fresh OTP record to ensure that the code had not already been consumed.

The load test returned:

| Result | Count |
|---|---:|
| Total requests | 50 |
| Successful requests (2xx) | 1 |
| HTTP 401 responses | 49 |
| Other failures | 0 |

The database record was then verified:

| OTP ID | Phone Number | Wrong Attempts | Is Used |
|---|---|---:|---:|
| 34 | 0790100005 | 0 | 1 |

Exactly one request successfully verified the OTP. The remaining 49 requests were rejected.

### 4. Why

#### Before the fix — Original behavior

The pre-fix concurrent test results must be recorded here from the original implementation.

The actual HTTP status counts and database values from the pre-fix run were not available in the recorded results. They should not be replaced with the post-fix results above.

#### Root cause

The OTP verification process needed to protect the wrong-attempt counter and OTP consumption from concurrent updates.

Without an atomic database operation, multiple requests could read the same OTP state before any request updated it. This could allow wrong-attempt updates to overwrite one another or allow multiple requests to pass validation before the OTP was marked as used.

### 5. Fix

The OTP verification logic was updated to use atomic database updates through EF Core `ExecuteUpdateAsync`.

The successful verification operation updates the OTP only when the record is still unused, unexpired, and within the wrong-attempt limit.

The update marks the OTP as used in the database as part of the same atomic operation.

Wrong-attempt updates increment the counter directly in the database, preventing concurrent requests from overwriting each other's updates.

### 6. Proof

The post-fix concurrent tests confirmed the expected behavior:

- 50 concurrent wrong-code requests were rejected.
- The wrong-attempt counter stopped at the configured maximum of 5.
- The OTP remained unused after the wrong-code test.
- 50 concurrent correct-code requests resulted in exactly 1 successful verification.
- The remaining 49 requests were rejected.
- The successfully verified OTP was marked as used in the database.

**Conclusion:** The post-fix OTP concurrency tests confirmed that the maximum wrong-attempt limit could not be exceeded during the tested scenario and that a valid OTP could only be successfully consumed once.

---

## Part 4 — Concurrent Refresh Token Rotation

### 1. Experiment

The refresh token endpoint was tested by sending two concurrent refresh requests using the same refresh token.

The expected behavior was to allow only one request to rotate the token. The second request should return `401 Unauthorized` without logging out the legitimate user.

### 2. Expected

Only one request should successfully rotate the old refresh token.

The losing concurrent request should return `401 Unauthorized`.

The newly issued refresh token from the winning request should remain valid.

A later reuse attempt with the old refresh token should trigger refresh token family revocation.

### 3. Observed

#### Initial experiment — Before the fix

Two concurrent refresh requests were sent using the same refresh token.

| Result | Count |
|---|---:|
| Concurrent refresh requests | 2 |
| Successful responses (`200 OK`) | 2 |
| Unauthorized responses (`401`) | 0 |
| New refresh tokens returned | 2 |
| Successful follow-up refresh requests | 2 |

Both requests successfully rotated the same old refresh token.

Both newly issued refresh tokens also worked, confirming that two active refresh tokens were created from one token.

#### Experiment — After the fix

Two concurrent refresh requests were sent using the same refresh token.

| Result | Count |
|---|---:|
| Concurrent refresh requests | 2 |
| Successful responses (`200 OK`) | 1 |
| Unauthorized responses (`401`) | 1 |
| New refresh tokens returned | 1 |
| Successful follow-up refresh requests | 1 |
| Unauthorized follow-up responses | 0 |

The losing request returned:

`Refresh token was already used.`

The winning request's new refresh token successfully completed another refresh.

### 4. Why

#### Before the fix

Both concurrent requests could read the same refresh token as active before either request revoked it.

| Request A | Request B |
|---|---|
| Loads the refresh token. | Loads the same refresh token. |
| Checks that the token is active. | Checks that the token is active. |
| Creates a replacement token. | Creates another replacement token. |
| Revokes the old token. | Revokes the old token. |
| Saves the changes. | Saves the changes. |

The original implementation loaded the refresh token and checked whether it was revoked.

It then inserted a replacement token and revoked the old token using separate operations.

The database transaction alone did not prevent both requests from passing the initial validation.

### 5. Fix

The refresh operation was updated to atomically claim the old refresh token using a conditional database update.

The update checks that the token:

- Matches the expected token record.
- Has not already been revoked.
- Has not expired.

Only one request can successfully update the old token.

The operation is performed inside a transaction with the replacement token insertion.

If the conditional update affects zero rows, the transaction is rolled back and the request returns `401 Unauthorized`.

This distinguishes a concurrent request that lost the rotation race from a later reuse attempt.

### 6. Proof

The post-fix test confirmed that exactly one concurrent request won.

The losing request did not revoke the winner's token or log out the user.

#### Reuse detection verification

The following test was performed:

1. A new refresh token was obtained through login.
2. The token was used successfully to obtain a replacement refresh token.
3. The old refresh token was kept for the reuse test.
4. After waiting one minute, the old refresh token was submitted again.
5. The old token returned `401 Unauthorized` with the message `Refresh token reuse detected.`
6. The previously issued replacement refresh token was tested and failed.
7. A new login was performed, and the newly issued refresh token worked successfully.

These results confirmed that reuse detection revoked the previous refresh token family, while a fresh login could establish a new session.

**Conclusion:** The refresh token concurrency issue was fixed. The system now allows only one request to rotate a refresh token. A concurrent request that loses the race receives `401 Unauthorized` without revoking the winning session. A later reuse attempt with an already revoked token still triggers refresh token family revocation.

---

## Part 5 — Duplicate Order Creation (Idempotency)

### 1. Experiment

The same customer could submit the same order multiple times by double-clicking the order button or retrying a request.

The test used the `Idempotency-Key` request header to identify repeated requests as the same logical order.

### 2. Expected

Repeated requests from the same customer using the same idempotency key should return the original order instead of creating duplicate orders.

Different customers should be able to use the same key independently.

Requests without an idempotency key should remain supported and create separate orders.

### 3. Observed

#### Before the fix — Original behavior

The actual pre-fix results must be recorded here from the original implementation.

The exact HTTP status counts, response bodies, order IDs, and database order count from the pre-fix run were not available in the recorded results. Do not use the post-fix results as the before-fix results.

#### After the fix

The following post-fix verification was recorded:

- Sent 10 concurrent requests using the same customer and idempotency key. All requests succeeded and returned the same Order ID: `1500280`.
- Sent two additional requests using the same key after the initial requests. Both returned the same original order.
- Sent requests from a second customer using the same key. The second customer received a separate order, `1500281`, confirming that idempotency is scoped to the customer.
- Created two orders without an `Idempotency-Key`. Both orders were saved successfully with different IDs: `1500283` and `1500284`. Their `IdempotencyKey` values were `NULL`.

### 4. Why

#### Before the fix

The order creation endpoint did not identify repeated requests as the same logical order.

Each request could proceed through order creation independently.

A retry after the first order was created could also return a `422` response because the cart was already empty, instead of returning the original order.

#### After the fix

The idempotency key identifies a logical order request for a specific customer.

The database unique index prevents duplicate customer/key pairs, and SQL Server application locking serializes requests using the same customer and key before the existing order is read.

### 5. Fix

The following changes were made:

1. Added an optional `Idempotency-Key` request header. The client generates a unique key for each real order and reuses the same key when retrying that order.
2. Added a nullable `IdempotencyKey` property to the `Order` entity and saved the key with the order.
3. Checked for an existing order using the current customer's ID and the idempotency key before validating the cart. If an order already exists, the service returns the original order.
4. Added a unique filtered index on `CustomerId` and `IdempotencyKey`. The index applies only when `IdempotencyKey` is not `NULL`.
5. Added SQL Server application locking to serialize requests using the same customer and key. Also handled unique constraint errors `2601` and `2627` by rolling back and retrieving the original order for the same customer and key.
6. Kept the idempotency key optional. Requests without a key can create separate orders, and multiple `NULL` keys are allowed by the filtered unique index.

### 6. Proof

The post-fix tests confirmed that repeated requests with the same customer and idempotency key return the original order instead of creating duplicates.

Different customers can use the same key independently, and requests without a key remain supported.

**Conclusion:** The idempotency implementation prevents duplicate order creation for repeated requests using the same customer and key.

---

## Part 6 — Two Orders Waiting for Each Other

### 1. Experiment

Selected two active products from Store 267:

- P1: Product `160915` — Unbranded Wooden Keyboard 913
- P2: Product `175415` — Ergonomic Concrete Soap 15413

Both products initially had stock quantity 100.

Two customers sent orders concurrently with opposite item order:

- Customer A: P1, then P2
- Customer B: P2, then P1

The LoadTester sent 20 concurrent pairs, for a total of 40 requests.

### 2. Expected

The concurrent orders should complete without a SQL Server deadlock.

Both requests should acquire product locks in a consistent order, regardless of the order in which the customer submitted the products.

### 3. Observed

#### Initial experiment

The first test completed successfully:

- Total requests: 40
- Successful orders: 40
- Failed orders: 0
- No SQL Server deadlock error 1205 was observed in the LoadTester output.

The service already acquired product update locks in ascending ProductId order. Therefore, both orders followed the same lock acquisition order, preventing the opposing lock sequence required for this deadlock.

#### Retest after the fix

The LoadTester sent another 20 concurrent pairs, for a total of 40 requests.

Results:

- Total requests: 40
- Successful orders: 40
- Failed orders: 0
- No deadlock error 1205 was observed in the LoadTester output.

### 4. Why

The two customers submitted the products in opposite order.

| Customer A | Customer B |
|---|---|
| Requests P1, then P2. | Requests P2, then P1. |
| Could hold a lock on P1 while waiting for P2. | Could hold a lock on P2 while waiting for P1. |

If each transaction acquired locks in the customer's submitted order, the two transactions could wait for each other.

However, the service acquired product update locks in ascending ProductId order. Both requests therefore used the same lock acquisition order instead of following the opposite item order submitted by the customers.

No deadlock error 1205 was observed in the recorded tests.

### 5. Fix

The stock-decrement loop was changed to process request items in ascending ProductId order:

`request.Items.OrderBy(i => i.ProductId)`

The product locking loop also continues to acquire locks in ascending ProductId order.

This ensures orders process products using a consistent order, regardless of the order submitted by the customer.

### 6. Proof

The second test saved orders `1500286` through `1500325`, totaling 40 orders.

The database also contained order `1500285` from an earlier request, which explains the additional stock decrement.

Final stock quantity:

| Product ID | Final Stock |
|---|---:|
| 160915 | 19 |
| 175415 | 19 |

The final stock matches the recorded orders. No stock correction was required.

**Conclusion:** The deadlock was prevented by using a consistent ascending ProductId order when acquiring product locks and decrementing stock. Both concurrent test runs completed with all 40 requests successful and no deadlock observed.

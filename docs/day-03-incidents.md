### Incident: Concurrent Order Creation Deadlock

- Endpoint: POST /api/v1/orders
- Test: Multiple concurrent order creation requests
- Observed: Some requests returned HTTP 201, while others returned HTTP 500.
- SQL Error: 1205 - Transaction was deadlocked and chosen as the deadlock victim.
- Location: OrderService.CreateOrderAsync, SaveChangesAsync (line 229).
- Result: Deadlock reproduced during concurrent order creation.
- Note: No conclusion about duplicate orders or inventory overselling was made from this test.

## Part 1 — Last Item Sold Multiple Times

### 1. Setup

**Product:** Awesome Cotton Chair 19  
**Product ID:** `160021`  
**Store ID:** `273`  
**Initial Stock:** `1`

The product stock was set to 1 before running the concurrent order test.

### 2. Concurrent Requests

Using the `DeliveryPlatform.LoadTester` console application, 50 concurrent order requests were sent to:

`POST /api/v1/orders`

Each request attempted to purchase quantity 1 of product `160021`.

### 3. Observed Results

The load test returned:

| Result | Count |
|---|---:|
| Total requests | 50 |
| Successful requests (2xx) | 1 |
| Failed requests | 49 |
| HTTP 422 responses | 49 |

The requests that could not purchase the product were rejected with HTTP 422 because the available stock was insufficient.

### 4. Database Verification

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

### 5. Concurrency Protection

The current `OrderService` implementation uses a database transaction and SQL Server's `UPDLOCK` when reading the product row.

This lock prevents concurrent transactions from simultaneously proceeding with the same stock value. After the first transaction purchases the item and commits, the remaining requests read the updated stock quantity of 0 and are rejected by the insufficient-stock business rule.

No additional code change was required for this test because the existing locking mechanism already prevented overselling.

### 6. Retest and Conclusion

The concurrent test and database verification confirmed the expected behavior:

- 50 concurrent requests were sent.
- Exactly 1 order succeeded.
- 49 requests were rejected with HTTP 422.
- Stock decreased from 1 to 0.
- No overselling occurred.

**Conclusion:** The last available item was sold only once. The existing transaction and `UPDLOCK` mechanism successfully protected the product stock during this concurrent test.
### Important Note — Deadlock vs. Overselling

The previous concurrent order creation test reproduced a SQL Server deadlock (error 1205). This is a separate concurrency issue from inventory overselling.

The Part 1 test specifically verified inventory protection and confirmed that only one order was created for the single available item.

The successful inventory test does not prove that the previous deadlock issue has been resolved.
### Part 2 — Incident 2: Two Orders, One Counter Number

#### Incident
Concurrent order requests could potentially generate duplicate order-code counters if the counter value was generated using a read-last-and-increment approach.

#### Test Setup
- Product ID: `160021`
- Store ID: `273`
- Initial stock: `1000`
- Customers: `5`
- Concurrent requests per batch: `5`
- Total batches: `20`
- Total order requests: `100`

Each customer used their own authentication token and delivery address. Five order requests were sent concurrently in each batch.

#### Test Results
- Total requests: `100`
- Successful requests: `100`
- Failed requests: `0`
- Server errors (5xx): `0`
- Total test time: approximately `4974 ms`

#### Database Verification
Verified orders with IDs from `1500158` to `1500257`.

| Check | Result |
|---|---:|
| Total orders | 100 |
| Distinct counters | 100 |
| Distinct order codes | 100 |
| Duplicate counters | 0 rows |

The last three digits of the order codes were sequential from `158` through `257`, with no duplicate counters in this test.

#### Conclusion
The concurrent test successfully created 100 orders with distinct order-code counters and no duplicate order codes.

This test verifies the 100-request concurrency scenario. It does not verify counter rollover from `999` to `000` or prove that a duplicate-key collision is handled gracefully. Those cases require separate verification and bounded duplicate-key retry handling.
## Part 3 — Incident 3: OTP Concurrency Vulnerabilities

### Incident

Concurrent OTP verification requests could potentially bypass the maximum wrong-attempt limit or allow the same OTP to be verified multiple times.

The verification process needed database-level concurrency protection to ensure that wrong attempts were counted safely and that a valid OTP could only be consumed once.

### 1. Test Setup

The OTP verification endpoint was tested:

`POST /api/v1/auth/verify-otp`

The request body contained the phone number and OTP code:

```json
{
  "phoneNumber": "0790100005",
  "code": "123456"
}
```

The configured maximum number of wrong attempts was 5.

The tests used the `DeliveryPlatform.LoadTester` console application to send 50 concurrent requests.

### 2. Experiment 1 — Wrong OTP Concurrency

A new OTP was requested for phone number `0790100005`.

Before the test, the database record was verified:

| OTP ID | Wrong Attempts | Is Used |
|---|---:|---:|
| 33 | 0 | 0 |

The load tester then sent 50 concurrent verification requests using an incorrect OTP code.

### 3. Experiment 1 — Observed Results

The load test returned:

| Result | Count |
|---|---:|
| Total requests | 50 |
| HTTP 200 responses | 0 |
| HTTP 401 responses | 50 |
| Other failures | 0 |

All 50 requests were rejected with HTTP 401.

After the test, the database record was checked:

| OTP ID | Wrong Attempts | Is Used |
|---|---:|---:|
| 33 | 5 | 0 |

The database recorded exactly 5 wrong attempts. The maximum wrong-attempt limit was not exceeded, and the OTP remained unused.

### 4. Experiment 2 — Correct OTP Concurrency

A new OTP was requested for phone number `0790100005`.

The load tester sent 50 concurrent verification requests using the correct OTP code.

The test was performed against a fresh OTP record to ensure that the code had not already been consumed.

### 5. Experiment 2 — Observed Results and Database Verification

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

The database confirmed that the OTP was marked as used and could not be consumed again.

### 6. Concurrency Protection and Conclusion

The OTP verification logic was updated to use atomic database updates through EF Core `ExecuteUpdateAsync`.

The successful verification operation updates the OTP only when the record is still unused, unexpired, and within the wrong-attempt limit. The update marks the OTP as used in the database as part of the same atomic operation.

Wrong-attempt updates increment the counter directly in the database, preventing concurrent requests from overwriting each other's updates.

The concurrent tests confirmed the expected behavior:

- 50 concurrent wrong-code requests were rejected.
- The wrong-attempt counter stopped at the configured maximum of 5.
- The OTP remained unused after the wrong-code test.
- 50 concurrent correct-code requests resulted in exactly 1 successful verification.
- The remaining 49 requests were rejected.
- The successfully verified OTP was marked as used in the database.

**Conclusion:** The OTP concurrency tests confirmed that the maximum wrong-attempt limit could not be exceeded during the tested scenario and that a valid OTP could only be successfully consumed once.
## Part 4 — Incident 4: Concurrent Refresh Token Rotation

### 1. Incident Description

The refresh token endpoint allowed two concurrent requests to use the same refresh token.

The expected behavior was to allow only one request to rotate the token. The second request should return `401 Unauthorized` without logging out the legitimate user.

### 2. Initial Experiment — Before the Fix

Two concurrent refresh requests were sent using the same refresh token.

Observed results:

| Result | Count |
|---|---:|
| Concurrent refresh requests | 2 |
| Successful responses (`200 OK`) | 2 |
| Unauthorized responses (`401`) | 0 |
| New refresh tokens returned | 2 |
| Successful follow-up refresh requests | 2 |

Both requests successfully rotated the same old refresh token.

Both newly issued refresh tokens also worked, confirming that two active refresh tokens were created from one token.

**Conclusion:** The original implementation allowed both concurrent requests to win the refresh token rotation race.

### 3. Root Cause

The original implementation loaded the refresh token and checked whether it was revoked.

It then inserted a replacement token and revoked the old token using separate operations.

Both concurrent requests could read the old token as active before either request revoked it.

The database transaction alone did not prevent both requests from passing the initial validation.

### 4. Fix — Atomic Refresh Token Claim

The refresh operation was updated to atomically claim the old refresh token using a conditional database update.

The update checks that the token:

- Matches the expected token record.
- Has not already been revoked.
- Has not expired.

Only one request can successfully update the old token.

The operation is performed inside a transaction with the replacement token insertion.

If the conditional update affects zero rows, the transaction is rolled back and the request returns `401 Unauthorized`.

This distinguishes a concurrent request that lost the rotation race from a later reuse attempt.

### 5. Experiment — After the Fix

Two concurrent refresh requests were sent using the same refresh token.

Observed results:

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

**Conclusion:** Exactly one concurrent request won. The losing request did not revoke the winner's token or log out the user.

### 6. Reuse Detection Verification

The following test was performed:

1. A new refresh token was obtained through login.
2. The token was used successfully to obtain a replacement refresh token.
3. The old refresh token was kept for the reuse test.
4. After waiting one minute, the old refresh token was submitted again.
5. The old token returned `401 Unauthorized` with the message `Refresh token reuse detected.`
6. The previously issued replacement refresh token was tested and failed.
7. A new login was performed, and the newly issued refresh token worked successfully.

These results confirmed that reuse detection revoked the previous refresh token family, while a fresh login could establish a new session.

### Final Conclusion

The refresh token concurrency issue was fixed.

The system now allows only one request to rotate a refresh token. A concurrent request that loses the race receives `401 Unauthorized` without revoking the winning session.

A later reuse attempt with an already revoked token still triggers refresh token family revocation.

The tests confirmed both concurrency protection and refresh token reuse detection.
### Incident 5: Duplicate Order Creation (Idempotency)

**Problem**

The same customer could submit the same order multiple times by double-clicking the order button or retrying a request. This could create duplicate orders. Retrying after the first order was created could also return a `422` response because the cart was already empty.

**Root Cause**

The order creation endpoint did not identify repeated requests as the same logical order. Each request could proceed through order creation independently.

**Solution**

1. Added an optional `Idempotency-Key` request header. The client generates a unique key for each real order and reuses the same key when retrying that order.
2. Added a nullable `IdempotencyKey` property to the `Order` entity and saved the key with the order.
3. Checked for an existing order using the current customer's ID and the idempotency key before validating the cart. If an order already exists, the service returns the original order.
4. Added a unique filtered index on `CustomerId` and `IdempotencyKey`. The index applies only when `IdempotencyKey` is not `NULL`.
5. Added SQL Server application locking to serialize requests using the same customer and key. Also handled unique constraint errors `2601` and `2627` by rolling back and retrieving the original order for the same customer and key.
6. Kept the idempotency key optional. Requests without a key can create separate orders, and multiple `NULL` keys are allowed by the filtered unique index.

**Verification**

- Sent 10 concurrent requests using the same customer and idempotency key. All requests succeeded and returned the same Order ID: `1500280`.
- Sent two additional requests using the same key after the initial requests. Both returned the same original order.
- Sent requests from a second customer using the same key. The second customer received a separate order, `1500281`, confirming that idempotency is scoped to the customer.
- Created two orders without an `Idempotency-Key`. Both orders were saved successfully with different IDs: `1500283` and `1500284`. Their `IdempotencyKey` values were `NULL`.

**Result**

Repeated requests with the same customer and idempotency key return the original order instead of creating duplicates. Different customers can use the same key independently, and requests without a key remain supported.

## Part 6 — Incident 6: Two Orders Waiting for Each Other

### 1. Reproduce the incident

Selected two active products from Store 267:

- P1: Product 160915 — Unbranded Wooden Keyboard 913
- P2: Product 175415 — Ergonomic Concrete Soap 15413

Both products initially had stock quantity 100.

Two customers sent orders concurrently with opposite item order:

- Customer A: P1, then P2
- Customer B: P2, then P1

The LoadTester sent 20 concurrent pairs (40 requests).

### 2. Observe the result before the fix

The first test completed successfully:

- Total requests: 40
- Successful orders: 40
- Failed orders: 0
- No SQL Server deadlock error 1205 was observed in the LoadTester output.

The service already acquired product update locks in ascending ProductId order. Therefore, both orders followed the same lock acquisition order, preventing the opposing lock sequence required for this deadlock.

### 3. Deadlock error

No deadlock error 1205 was observed during the first test. The products were locked in a consistent ascending ProductId order.

### 4. Apply the fix

The stock-decrement loop was changed to process request items in ascending ProductId order:

`request.Items.OrderBy(i => i.ProductId)`

The product locking loop also continues to acquire locks in ascending ProductId order.

This ensures orders process products using a consistent order, regardless of the order submitted by the customer.

### 5. Repeat the test after the fix

The LoadTester sent another 20 concurrent pairs (40 requests).

Results:

- Total requests: 40
- Successful orders: 40
- Failed orders: 0
- No deadlock error 1205 was observed in the LoadTester output.

### 6. Verify saved orders and stock

The second test saved orders 1500286 through 1500325, totaling 40 orders.

The database also contained order 1500285 from an earlier request, which explains the additional stock decrement.

Final stock quantity:

- Product 160915: 19
- Product 175415: 19

The final stock matches the recorded orders. No stock correction was required.

### Conclusion

The deadlock was prevented by using a consistent ascending ProductId order when acquiring product locks and decrementing stock. Both concurrent test runs completed with all 40 requests successful and no deadlock observed.

### Part 7 — My Concurrency Toolkit

1. **Race condition and lost update:** In Part 1, two PATCH requests read the same product row, and the later save overwrote the earlier request's change.

2. **Transactions and atomicity:** A transaction groups database changes so they commit together or roll back together. I used a transaction when creating an order and updating product stock.

3. **Isolation levels:**
   - `Read Committed` prevents dirty reads, but two transactions can still read the same value at different times and make conflicting decisions.
   - `Serializable` prevents concurrent transactions from creating certain read/write races by locking the range of data they use.
   - SQL Server uses `Read Committed` by default unless the database or connection settings change it.

4. **Optimistic and pessimistic concurrency:** Optimistic concurrency lets requests work without locking and checks for conflicts when saving, often using a rowversion. Pessimistic concurrency locks data before changing it. I used pessimistic locking with `UPDLOCK` for order stock. My rule is to use optimistic concurrency when conflicts are uncommon, and pessimistic concurrency when concurrent changes must be controlled before proceeding.

5. **One atomic update:** A single conditional `UPDATE` can check and change stock in one database operation, for example subtracting quantity only when `StockQuantity >= quantity`. This avoids the gap between reading stock and saving a separate change.

6. **Unique constraints as the last guard:** Application checks alone cannot guarantee uniqueness when requests run together. In Part 5, the unique index on CustomerId and IdempotencyKey prevents duplicate orders; I catch SQL Server unique-key errors 2601 or 2627 and return the customer's existing order instead of a server error.

7. **Idempotency:** An operation is safe to repeat when the same key identifies the same operation and a repeated request returns the original result instead of creating another order. I used this in Part 5 with the `Idempotency-Key` header.

8. **Another check-then-act race:** In `RequestCodeAsync`, the service checks whether a recent OTP request exists, then creates and saves a new OTP. Two concurrent requests for the same phone number could both pass the check before either saves, creating two OTPs and bypassing the waiting period. I identified this race but did not fix it today.
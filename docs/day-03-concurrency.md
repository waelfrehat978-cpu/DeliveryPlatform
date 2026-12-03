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
- Request Count: 50 concurrent requests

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

### Test Results

Test: Concurrent Order Creation

- Total requests: 50
- Successful (2xx): 50
- Failed: 0
- Total time: 4053 ms

### Database Verification

The database was checked after the test.

- Orders created: 50
- Distinct orders: 50
- Order lines: 50
- Orders with lines: 50

The database results matched the successful request count.

### Observation

All 50 requests succeeded in this test run, and the corresponding orders and order lines were found in the database.

A deadlock (SQL Server Error 1205) had occurred during an earlier concurrent test run. The successful run does not prove that the deadlock issue has been permanently resolved.

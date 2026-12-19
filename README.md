# DeliveryPlatform

A multi-store delivery platform backend built with ASP.NET Core 10 and Entity Framework Core 10.

The platform supports customer, partner, and admin authentication, store and product management, order processing, role-based authorization, refresh-token rotation, OTP verification, audit trails, application logging, and concurrency-safe order processing.

## Features

- Customer authentication using phone numbers and OTP verification.
- Partner and Admin authentication using email and password.
- JWT access tokens and refresh-token rotation.
- Refresh-token reuse detection.
- Role-based authorization and resource ownership validation.
- Store and product management.
- Order creation and inventory management.
- Order idempotency to prevent duplicate orders.
- Concurrency handling for inventory, OTP verification, and refresh tokens.
- Order code generation with duplicate-code retry handling.
- Audit trails for supported entities.
- Structured application logging.
- Load testing for concurrent order creation and deadlock investigation.

## Project Structure

The solution contains the following projects:

- `DeliveryPlatform.Api`: ASP.NET Core Web API, controllers, middleware, authentication configuration, and application startup.
- `DeliveryPlatform.Service`: Business logic, services, DTOs, authorization, and application interfaces.
- `DeliveryPlatform.Data`: EF Core DbContext, entities, database configuration, migrations, and data seeding.
- `DeliveryPlatform.LoadTester`: Console application used to test concurrent order creation and investigate SQL Server deadlocks.

## Technologies

- ASP.NET Core 10
- Entity Framework Core 10
- SQL Server
- JWT Bearer Authentication
- ASP.NET Core Identity Password Hasher
- Serilog
- HttpClient
- Task-based asynchronous programming

## Requirements

- .NET 10 SDK
- SQL Server
- Entity Framework Core tools

## Getting Started

### 1. Install the EF Core tool

Install the EF Core command-line tool once:

```bash
dotnet tool install --global dotnet-ef
```

### 2. Clone the repository

```bash
git clone https://github.com/waelfrehat978-cpu/DeliveryPlatform.git
cd DeliveryPlatform
```

### 3. Configure the application

Copy:

`DeliveryPlatform.Api/appsettings.Example.json`

to:

`DeliveryPlatform.Api/appsettings.json`

Open `appsettings.json` and configure the connection string, JWT settings, and seed credentials.

### 4. Create or update the database

From the solution root:

```bash
dotnet ef database update --project DeliveryPlatform.Data --startup-project DeliveryPlatform.Api
```

### 5. Seed development data

```bash
dotnet run --project DeliveryPlatform.Api -- --reseed
```

**Warning:** The `--reseed` option is intended for development and testing. It resets seeded data and may delete existing database records. Do not run it against a database containing data you need to keep.

### 6. Run the API

```bash
dotnet run --project DeliveryPlatform.Api
```

### 7. Open the API documentation

Swagger UI:

`http://localhost:5131/swagger`

Default API base URL:

`https://localhost:7195`

These are the default local development URLs. Actual URLs may depend on the application's launch settings.

## Configuration

Configure the following sections in `DeliveryPlatform.Api/appsettings.json`.

### ConnectionStrings

- `ConnectionStrings:DefaultConnection`: SQL Server connection string.

### Order

- `Order:DeliveryFee`: Default delivery fee. The example configuration uses `2.50`.

### Jwt

- `Jwt:Key`: Secret signing key. Use a secure key of at least 32 characters.
- `Jwt:Issuer`: Token issuer.
- `Jwt:Audience`: Token audience.
- `Jwt:AccessTokenMinutes`: Access token lifetime in minutes.
- `Jwt:RefreshTokenDays`: Refresh token lifetime in days.

Never commit real JWT keys or other secrets to source control.

### Otp

- `Otp:ExpiryMinutes`: OTP validity period.
- `Otp:MaxWrongTries`: Maximum incorrect verification attempts.
- `Otp:SecondsBetweenRequests`: Minimum time between OTP requests.
- `Otp:MaxRequestsPerHour`: Maximum OTP requests allowed per hour.

### Seed

- `Seed:AdminEmail`: Admin login email.
- `Seed:AdminPassword`: Admin login password.
- `Seed:PartnerPassword`: Shared password for seeded Partner accounts.

Do not commit real passwords or secret values to source control.

## Seeded Login Accounts

The seeder creates the following account types:

| Role | Login | Password |
|---|---|---|
| Admin | Value of `Seed:AdminEmail` | Value of `Seed:AdminPassword` |
| Partner | `partner{StoreId}@example.com` | Value of `Seed:PartnerPassword` |
| Customer | Phone number in the format `079` + Customer ID padded to 7 digits | OTP verification |

Each seeded Store has one Partner account, and each seeded Customer has one Customer account.

## Authentication

### Customer Authentication

Customers authenticate using their phone number and a one-time password (OTP).

The general flow is:

1. Request an OTP using the customer's phone number.
2. Verify the OTP.
3. Complete signup if the customer is registering for the first time.
4. Use the returned access token to access protected endpoints.

Customer accounts are created only after successful OTP verification and signup completion.

**Development note:** The current `LogSmsSender` implementation writes OTP codes to the API console log for local development and testing. It does not represent a production SMS delivery integration.

### Partner and Admin Authentication

Partners and Admins authenticate using their email address and password through the staff login endpoint.

The API returns access and refresh tokens after successful authentication.

## Token Security

- Access tokens are JWTs.
- Refresh tokens are generated using secure random values.
- Only hashed refresh tokens are stored in the database.
- Refresh tokens are rotated when used.
- Reuse of a revoked refresh token is detected and handled by the authentication service.
- Concurrent refresh requests using the same token are handled so that the token cannot be successfully reused multiple times.

## Authorization

The API supports three roles:

- `Customer`
- `Partner`
- `Admin`

Protected resources are checked against the authenticated user's permissions and ownership.

For example, Partner access to store-related resources is validated against the Partner's assigned Store.

Customer order creation uses the authenticated user's identity rather than trusting a customer ID supplied in the request.

## Order Processing

The order processing flow includes:

- Order creation and order code generation.
- Inventory validation and stock updates.
- Delivery fee calculation.
- Transactional order processing.
- Order ownership and resource authorization.
- Idempotency support for order creation.

### Inventory Concurrency

Concurrent order requests can cause race conditions when multiple requests attempt to purchase the same inventory.

The order processing implementation includes concurrency handling to prevent overselling when multiple requests compete for limited stock.

### Order Code Generation

Order codes are generated using a database sequence.

If a generated order code conflicts with the unique database index `IX_Order_OrderCode`, the application generates a new code and retries saving the order, with a limited number of attempts.

Duplicate order codes are handled separately from duplicate idempotency keys.

### Idempotency

Order creation supports the `Idempotency-Key` request header.

When the same customer submits repeated requests using the same idempotency key, the application prevents the creation of duplicate orders.

The database uses a unique filtered index on the customer and idempotency key combination.

Different customers can use the same idempotency key without affecting each other's orders.

## Concurrency and Reliability

Day 3 focused on identifying and fixing concurrency issues that can occur when multiple requests execute at the same time.

The work includes:

- Inventory race-condition handling.
- Preventing duplicate order counter values.
- Atomic OTP wrong-attempt counting.
- Concurrent refresh-token rotation protection.
- Order idempotency.
- Duplicate order code retry handling.
- Deadlock investigation during concurrent order creation.

These changes help maintain data consistency when multiple requests attempt to update the same resources.

## Logging and Audit Trails

The application uses structured application logging to record application events and errors.

Serilog is configured for console logging and rolling daily log files.

Audit trails record selected changes to supported entities, including the action, affected entity, timestamp, and user where available.

Application logs and audit trails serve different purposes:

- **Logging:** Helps diagnose application behavior and errors.
- **Audit trails:** Record selected data changes for traceability.

## Load Tester

The solution includes a console application named `DeliveryPlatform.LoadTester` for testing concurrent order creation and investigating potential SQL Server deadlocks.

### Configuration

Before running the load tester, make sure that:

- The API is running.
- The database is seeded with the required test data.
- Store `267` and the configured products exist.
- Customers `100004` and `100005` exist.
- Customer `100004` has address `140001`.
- Customer `100005` has address `140002`.
- Both customers have valid JWT access tokens.

### Run the Load Tester

From the solution root directory:

```bash
dotnet run --project DeliveryPlatform.LoadTester
```

### Required Input

The application asks for two JWT access tokens:

1. Customer A (`100004`) token.
2. Customer B (`100005`) token.

Both tokens must be valid and belong to the corresponding customers.

### Test Configuration

The current test uses:

- **20 pairs** of concurrent requests.
- **40 total order requests**.
- Store ID: `267`.
- Customer A: `100004`, Address ID: `140001`.
- Customer B: `100005`, Address ID: `140002`.
- Product IDs: `160915` and `175415`.

Each pair sends two order requests concurrently using `Task.WhenAll`.

The requests contain the same two products but use opposite product ordering to test concurrent access to the products.

### Results

After the test finishes, the application displays:

- Total number of pairs.
- Total number of requests.
- Successful orders.
- Failed orders.
- Total execution time.

Check the API logs for SQL Server deadlock error `1205` when investigating deadlock behavior.

**Note:** The current test configuration is defined directly in `Program.cs`. The pair count, customer IDs, address IDs, store ID, and product IDs are not entered interactively.

## Development Notes

- Use local development credentials only for testing.
- Do not commit `appsettings.json` if it contains real secrets.
- Do not expose OTP codes through production logging.
- Do not use the development `LogSmsSender` as a production SMS provider.
- Avoid running `--reseed` against databases containing important data.
- Configure secure JWT keys and passwords before deployment.
- Review logging and authentication settings before using the application in a production environment.
## Accessing the Hangfire Dashboard

The Hangfire Dashboard is available at:

`https://localhost:7195/hangfire`

Access is restricted to Admin users.

### Steps to access the Dashboard

1. Start the API application.
2. Log in using an Admin account:

   `POST /api/v1/auth/login`

   Include the Admin credentials in the JSON request body.

3. Copy the `accessToken` from the login response.
4. Create a Hangfire Dashboard session:

   `POST /api/v1/auth/hangfire-session`

   Add the following Authorization header:

   `Authorization: Bearer {accessToken}`

5. Open the Dashboard in your browser:

   `https://localhost:7195/hangfire`

The Dashboard session cookie is created by the session endpoint. The browser uses this cookie to authenticate Dashboard requests.

### Logout

To end the Dashboard session, send:

`POST /api/v1/auth/hangfire-logout`

Use the same Admin Bearer access token.

### Authorization

- Admin users can access the Dashboard.
- Partner and Customer users cannot create an Admin Dashboard session.
- Unauthenticated users cannot access the Dashboard.

# DeliveryPlatform — Day 2: API Security Attack Log

**Project:** DeliveryPlatform  
**Environment:** Local Development API  
**Base URL:** `https://localhost:7195`  
**Testing Tool:** Postman  
**Purpose:** Document 13 controlled security tests against the project's own API.

---

## Documentation and Verification Notes

The 13 security attack scenarios in this document were previously tested against the local DeliveryPlatform API. The user confirmed that the tests passed and the attacks were blocked.

The original response examples are retained below to preserve the documentation details. Where the exact response body was not saved, it is identified as an example rather than an exact Postman capture.

Known actual outcomes and status codes are recorded separately from response examples. No missing response bodies or test measurements have been invented.

---

## Result Summary

| Attack | Description | Result | HTTP Status |
|---|---|---|---|
| 1 | No Token | BLOCKED | 401 Unauthorized |
| 2 | Garbage Token | BLOCKED | 401 Unauthorized |
| 3 | Cross-Customer Order | BLOCKED | Exact status not retained |
| 4 | Cross-Store Product | BLOCKED | Exact status not retained |
| 5 | Tampered JWT | BLOCKED | 401 Unauthorized |
| 6 | alg:none JWT | BLOCKED | 401 Unauthorized |
| 7 | Expired Access Token | BLOCKED | 401 Unauthorized |
| 8 | Refresh Token Reuse | BLOCKED | 401 Unauthorized |
| 9 | OTP Guessing | BLOCKED | 401 Unauthorized |
| 10 | OTP Reuse | BLOCKED | 401 Unauthorized |
| 11 | OTP Flooding | BLOCKED | Request restriction confirmed; exact status not retained |
| 12 | Account Enumeration | BLOCKED | Generic response behavior confirmed |
| 13 | Signup Token Reuse / Invalid Token | BLOCKED | 401 Unauthorized |

**Overall Result:** 13/13 attack scenarios were previously reported as blocked. No unauthorized access was reported.

---

## Attack 1 — No Token

**Goal:** Verify that protected endpoints reject requests without an access token.

### Request

```http
GET /api/v1/orders/1
```

**Authorization:** No Auth

### Expected Response Example

```http
401 Unauthorized
```

### Example Response Body

```json
{
  "statusCode": 401,
  "message": "Unauthorized",
  "errors": null
}
```

### Actual Test Result

**Result:** BLOCKED  
**Actual HTTP Status:** `401 Unauthorized`  
**GOT IN:** No

### Conclusion

The protected endpoint rejected the unauthenticated request. An access token is required to access protected resources.

---

## Attack 2 — Garbage Token

**Goal:** Verify that the API rejects invalid or malformed JWT tokens.

### Request

```http
GET /api/v1/orders/1
Authorization: Bearer abc.def.ghi
```

### Expected Response Example

```http
401 Unauthorized
```

### Example Response Body

```json
{
  "statusCode": 401,
  "message": "Unauthorized",
  "errors": null
}
```

### Actual Test Result

**Result:** BLOCKED  
**Actual HTTP Status:** `401 Unauthorized`  
**GOT IN:** No

### Conclusion

The API rejected the malformed bearer token. A token must be valid and properly signed to authenticate a request.

---

## Attack 3 — Cross-Customer Order

**Goal:** Verify that Customer A cannot access an order belonging to Customer B.

### Test Setup

- Customer A: authenticated Customer A account.
- Customer B: owns the tested order.
- Customer B Order ID: `1108461`.
- Customer A attempts to access Customer B's order.

### Request

```http
GET /api/v1/orders/1108461
Authorization: Bearer {{customerAToken}}
```

### Expected Response Example

```http
403 Forbidden
```

### Example Response Body

```json
{
  "statusCode": 403,
  "message": "You are not authorized to access this resource.",
  "errors": null
}
```

### Actual Test Result

**Result:** BLOCKED  
**Actual HTTP Status:** Exact status code was not retained.  
**GOT IN:** No

### Conclusion

Customer A was prevented from accessing an order owned by Customer B. Order access is restricted to the authorized customer.

---

## Attack 4 — Cross-Store Product

**Goal:** Verify that a Partner cannot modify a product belonging to another store.

### Test Setup

- Partner A owns Store A.
- The tested product belongs to Store B.
- Partner A attempts to update the product belonging to Store B.

### Request

```http
PUT /api/v1/products/{productId}
Authorization: Bearer {{partnerAToken}}
```

### Request Body

```json
{
  "name": "Unauthorized Product Update",
  "price": 100.00
}
```

### Expected Response Example

```http
403 Forbidden
```

### Example Response Body

```json
{
  "statusCode": 403,
  "message": "You are not authorized to access this resource.",
  "errors": null
}
```

### Actual Test Result

**Result:** BLOCKED  
**Actual HTTP Status:** Exact status code was not retained.  
**GOT IN:** No

### Conclusion

Partner A was prevented from modifying a product belonging to another store. Product management is restricted by store ownership.

---

## Attack 5 — Tampered JWT

**Goal:** Verify that the API rejects a JWT whose signature or contents have been modified.

### Request

```http
GET /api/v1/orders/1
Authorization: Bearer {{tamperedToken}}
```

### Expected Response Example

```http
401 Unauthorized
```

### Example Response Body

```json
{
  "statusCode": 401,
  "message": "Unauthorized",
  "errors": null
}
```

### Actual Test Result

**Result:** BLOCKED  
**Actual HTTP Status:** `401 Unauthorized`  
**GOT IN:** No

### Conclusion

The modified JWT was rejected. The API validates the token signature and does not accept a token whose contents have been tampered with.

---

## Attack 6 — alg:none JWT

**Goal:** Verify that the API does not accept unsigned JWT tokens.

### Request

```http
GET /api/v1/orders/1
Authorization: Bearer {{unsignedToken}}
```

### Expected Response Example

```http
401 Unauthorized
```

### Example Response Body

```json
{
  "statusCode": 401,
  "message": "Unauthorized",
  "errors": null
}
```

### Actual Test Result

**Result:** BLOCKED  
**Actual HTTP Status:** `401 Unauthorized`  
**GOT IN:** No

### Conclusion

The unsigned JWT was rejected. The API does not allow authentication using a token with the `alg:none` algorithm.

---

## Attack 7 — Expired Access Token

**Goal:** Verify that expired access tokens cannot access protected endpoints.

### Request

```http
GET /api/v1/orders/1
Authorization: Bearer {{expiredAccessToken}}
```

### Expected Response Example

```http
401 Unauthorized
```

### Example Response Body

```json
{
  "statusCode": 401,
  "message": "Unauthorized",
  "errors": null
}
```

### Actual Test Result

**Result:** BLOCKED  
**Actual HTTP Status:** `401 Unauthorized`  
**GOT IN:** No

### Conclusion

The expired access token was rejected. The API validates token expiration before allowing access to protected resources.

---

## Attack 8 — Refresh Token Reuse

**Goal:** Verify that a refresh token cannot be reused after it has been rotated.

### Test Setup

1. Use a valid refresh token.
2. Submit the refresh request.
3. Receive a new access token and refresh token.
4. Attempt to reuse the old refresh token.

### Request

```http
POST /api/v1/auth/refresh
Content-Type: application/json
```

### Request Body

```json
{
  "refreshToken": "{{oldRefreshToken}}"
}
```

### Expected Response Example

```http
401 Unauthorized
```

### Example Response Body

```json
{
  "statusCode": 401,
  "message": "Invalid or revoked refresh token.",
  "errors": null
}
```

### Actual Test Result

**Result:** BLOCKED  
**Actual HTTP Status on Reuse:** `401 Unauthorized`  
**GOT IN:** No

### Conclusion

The old refresh token was rejected after rotation. Refresh-token rotation prevents the same refresh token from being used repeatedly.

---

## Attack 9 — OTP Guessing

**Goal:** Verify that OTP verification is protected against repeated incorrect attempts.

### Test Setup

- Request an OTP for a test phone number.
- Submit incorrect OTP values.
- Continue attempts until the configured wrong-attempt limit is reached.
- Attempt verification again.

### Request

```http
POST /api/v1/auth/verify-otp
Content-Type: application/json
```

### Request Body

```json
{
  "phoneNumber": "{{testPhone}}",
  "code": "{{incorrectOtp}}"
}
```

### Expected Response Example

```http
401 Unauthorized
```

### Example Response Body

```json
{
  "statusCode": 401,
  "message": "Invalid or expired OTP.",
  "errors": null
}
```

### Actual Test Result

**Result:** BLOCKED  
**Actual HTTP Status:** `401 Unauthorized`  
**GOT IN:** No

### Conclusion

Incorrect OTP verification was rejected, and the configured wrong-attempt limit was enforced. Repeated guesses could not bypass OTP verification.

---

## Attack 10 — OTP Reuse

**Goal:** Verify that an OTP cannot be used more than once.

### Test Setup

1. Request an OTP.
2. Verify the OTP successfully.
3. Submit the same OTP again.
4. Confirm that the previously used OTP is rejected.

### Request

```http
POST /api/v1/auth/verify-otp
Content-Type: application/json
```

### Request Body

```json
{
  "phoneNumber": "{{testPhone}}",
  "code": "{{previouslyUsedOtp}}"
}
```

### Expected Response Example

```http
401 Unauthorized
```

### Example Response Body

```json
{
  "statusCode": 401,
  "message": "Invalid or expired OTP.",
  "errors": null
}
```

### Actual Test Result

**Result:** BLOCKED  
**Actual HTTP Status:** `401 Unauthorized`  
**GOT IN:** No

### Conclusion

The previously used OTP was rejected on reuse. OTP verification cannot be completed repeatedly using the same code.

---

## Attack 11 — OTP Flooding

**Goal:** Verify that repeated OTP requests are controlled by rate limiting or another abuse-prevention mechanism.

### Test Setup

- Submit repeated OTP requests for the same test phone number.
- Observe whether the configured cooldown and request limits restrict repeated requests.

### Request

```http
POST /api/v1/auth/request-otp
Content-Type: application/json
```

### Request Body

```json
{
  "phoneNumber": "{{testPhone}}"
}
```

### Expected Response Example

```http
429 Too Many Requests
```

### Example Response Body

```json
{
  "statusCode": 429,
  "message": "Too many requests. Please try again later.",
  "errors": null
}
```

### Actual Test Result

**Result:** BLOCKED  
**Actual Outcome:** Repeated requests were restricted by the configured OTP request limits.  
**Actual HTTP Status:** Exact status code was not retained.  
**GOT IN:** No

### Conclusion

The OTP request restrictions prevented unrestricted repeated requests. The configured cooldown and request limits provide protection against OTP flooding.

---

## Attack 12 — Account Enumeration

**Goal:** Verify that authentication responses do not reveal whether a phone number or staff email exists.

Four request types were tested. Each type was executed five times, for a total of 20 requests.

### Test A — Registered Phone

**Request**

```http
POST /api/v1/auth/request-otp
Content-Type: application/json
```

**Request Body**

```json
{
  "phoneNumber": "{{registeredPhone}}"
}
```

**Actual Known Response Message**

```text
If this phone number is valid, a code was sent.
```

**Runs:** 5  
**Result:** BLOCKED — generic response does not disclose account existence.

### Test B — Unregistered Phone

**Request**

```http
POST /api/v1/auth/request-otp
Content-Type: application/json
```

**Request Body**

```json
{
  "phoneNumber": "{{unregisteredPhone}}"
}
```

**Response Behavior**

The request uses the same generic response pattern:

```text
If this phone number is valid, a code was sent.
```

**Runs:** 5  
**Result:** BLOCKED — response does not disclose whether the phone number is registered.

### Test C — Registered Staff Email With Wrong Password

**Request**

```http
POST /api/v1/auth/staff-login
Content-Type: application/json
```

**Request Body**

```json
{
  "email": "{{registeredStaffEmail}}",
  "password": "{{wrongPassword}}"
}
```

**Expected Generic Login Response Example**

```http
401 Unauthorized
```

```json
{
  "statusCode": 401,
  "message": "Invalid email or password.",
  "errors": null
}
```

**Runs:** 5  
**Result:** BLOCKED — login was denied.

### Test D — Unregistered Staff Email With Wrong Password

**Request**

```http
POST /api/v1/auth/staff-login
Content-Type: application/json
```

**Request Body**

```json
{
  "email": "{{unregisteredStaffEmail}}",
  "password": "{{wrongPassword}}"
}
```

**Expected Generic Login Response Example**

```http
401 Unauthorized
```

```json
{
  "statusCode": 401,
  "message": "Invalid email or password.",
  "errors": null
}
```

**Runs:** 5  
**Result:** BLOCKED — login was denied.

### Account Enumeration Comparison

| Case | Runs | Result |
|---|---:|---|
| Registered phone | 5 | Generic response |
| Unregistered phone | 5 | Generic response |
| Registered staff email, wrong password | 5 | Login denied |
| Unregistered staff email, wrong password | 5 | Login denied |
| **Total** | **20** | **Enumeration blocked** |

### Staff Login Response Time Comparison

The staff-login timing test was performed using the same incorrect password for both cases:

- Registered staff email: `partner273@example.com`
- Unregistered staff email: `nobody@example.com`
- Incorrect password: `WrongPassword123!`

Each case was tested five times. All ten requests returned:

`401 Unauthorized — Invalid credentials.`

#### Recorded HTTP Response Times

| Attempt | Registered Staff Email | Unregistered Staff Email |
|---|---:|---:|
| 1 | 1780.99 ms | 1849.06 ms |
| 2 | 175.89 ms | 202.22 ms |
| 3 | 135.35 ms | 131.96 ms |
| 4 | 100.28 ms | 100.47 ms |
| 5 | 131.88 ms | 139.71 ms |

**Timing Analysis**

The first request in each group was significantly slower because of application startup and warm-up. Therefore, the comparison below excludes the first request from each group.

| Measurement | Registered Email | Unregistered Email |
|---|---:|---:|
| Average response time (after warm-up) | 135.85 ms | 143.59 ms |

**Average Difference:** 7.74 ms

The measured response times were reasonably close in this test sample. This indicates that the dummy password-hash verification helps reduce the timing difference between existing and non-existing staff accounts.

These measurements provide evidence of improved timing consistency, but they do not prove that account enumeration is impossible under all conditions.

### Conclusion

The account-enumeration tests were performed using registered and unregistered phone numbers and staff emails. The generic response behavior prevented the tested requests from revealing account existence.

The staff-login timing comparison also showed similar average response times after excluding the initial warm-up requests.

---

## Attack 13 — Signup Token Reuse / Invalid Token

**Goal:** Verify that the signup process requires a valid signup token and that a used token cannot be reused.

### Test Setup

1. Complete customer signup using a valid signup token.
2. Attempt to use the same signup token again.
3. Attempt signup using an invalid signup token.

### Request

```http
POST /api/v1/auth/complete-signup
Content-Type: application/json
```

### Request Body

```json
{
  "signupToken": "{{usedOrInvalidSignupToken}}",
  "firstName": "Test",
  "lastName": "Customer",
  "email": "test@example.com"
}
```

### Expected Response Example

```http
401 Unauthorized
```

### Example Response Body

```json
{
  "statusCode": 401,
  "message": "Invalid or expired signup token.",
  "errors": null
}
```

### Actual Test Result

**Result:** BLOCKED  
**Actual HTTP Status:** `401 Unauthorized`  
**GOT IN:** No

### Conclusion

The reused or invalid signup token was rejected. Signup requires a valid token, and a previously used token cannot be used to complete another signup.

---

## Final Assessment

- Total security attack scenarios: **13**
- Previously tested and reported blocked: **13**
- Unauthorized access reported: **0**
- Account-enumeration cases: **4**
- Account-enumeration requests: **20 total (5 runs per case)**
- Refresh-token reuse: **Blocked**
- OTP guessing and reuse: **Blocked**
- Signup-token reuse / invalid token: **Blocked**

The test outcomes above reflect the user's previously confirmed test results. Exact response bodies and some status codes were not retained for every scenario, so the examples are not presented as verbatim Postman captures.

## Security Notes

- Never store JWT tokens, refresh tokens, signup tokens, OTP codes, passwords, or real phone numbers in this document.
- Keep all security testing limited to the locally owned development API.
- Any attack marked **GOT IN** must be investigated, fixed, and retested.
- Preserve both original and retest results when a security fix is applied.
- Distinguish actual test observations from example response bodies.
- Do not replace missing response captures with invented server responses.
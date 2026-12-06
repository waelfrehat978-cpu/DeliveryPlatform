# part 0 LoadTesterCode

وصف الاختبار:

هذا الاختبار يرسل طلبًا واحدًا ثم 50 طلبًا بشكل متزامن إلى endpoint إنشاء الطلبات. الهدف هو مقارنة الوقت الذي تستغرقه الطلبات عندما تعمل معًا، وملاحظة كيف يتعامل الـ API مع الطلبات المتزامنة.
ملاحظة: الاختبار يستخدم سلة فارغة (items: []) كما هو موضح في الكود.

using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;

const string baseUrl = "https://localhost:7195";
const string endpoint = "/api/v1/orders";
const int count = 50;

Console.WriteLine("=== PART 0: OVERLAP TEST ===");
Console.Write("Customer JWT (cart should be empty): ");
var token = Console.ReadLine()?.Trim() ?? "";
if (string.IsNullOrWhiteSpace(token)) return;

using var handler = new HttpClientHandler
{
    // Local development certificate only.
    ServerCertificateCustomValidationCallback =
        HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
};
using var http = new HttpClient(handler) { BaseAddress = new Uri(baseUrl) };
http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

var body = """{"storeId":267,"addressId":140002,"paymentMethod":0,"items":[]}""";

async Task<long> RunAsync(int requestCount)
{
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var tasks = Enumerable.Range(0, requestCount).Select(async _ =>
    {
        await gate.Task;
        using var response = await http.PostAsync(endpoint,
            new StringContent(body, Encoding.UTF8, "application/json"));
        return (int)response.StatusCode;
    }).ToArray();

    var timer = Stopwatch.StartNew();
    gate.SetResult();
    var codes = await Task.WhenAll(tasks);
    timer.Stop();

    Console.WriteLine($"Requests: {requestCount}; Time: {timer.ElapsedMilliseconds} ms");
    foreach (var group in codes.GroupBy(x => x).OrderBy(x => x.Key))
        Console.WriteLine($"HTTP {group.Key}: {group.Count()}");
    return timer.ElapsedMilliseconds;
}

Console.WriteLine("Run with 1 request, then with 50 requests. Use an EMPTY cart.");
await RunAsync(1);
await RunAsync(count);
Console.WriteLine("Compare times: 50 overlapping requests should take only a little longer than 1.");


# part 1 LoadTesterCode

وصف الاختبار:

هذا الاختبار يرسل 50 طلبًا متزامنًا لشراء آخر قطعة متوفرة من منتج مخزونه يساوي 1. 
الهدف هو التأكد من أن النظام يمنع بيع نفس القطعة لأكثر من عميل
، بحيث ينجح طلب واحد فقط، وترجع بقية الطلبات برفض مناسب بسبب عدم توفر المخزون.


using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;

const string baseUrl = "https://localhost:7195";
const string endpoint = "/api/v1/orders";
const int requestCount = 50;
const int storeId = 273;
const int addressId = 140001; // Customer 120004 address used in the earlier test; change if needed.
const int productId = 160021;

Console.WriteLine("=== PART 1: LAST ITEM STOCK RACE ===");
Console.WriteLine("Before running: set product stock to 1 and add product quantity 1 to this customer's cart.");
Console.Write("Customer JWT: ");
var token = Console.ReadLine()?.Trim() ?? "";
if (string.IsNullOrWhiteSpace(token)) return;

using var handler = new HttpClientHandler
{
    ServerCertificateCustomValidationCallback =
        HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
};
using var http = new HttpClient(handler) { BaseAddress = new Uri(baseUrl) };
http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

var body = new
{
    storeId,
    addressId,
    paymentMethod = 0,
    items = new[] { new { productId, quantity = 1 } }
};

var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var timer = Stopwatch.StartNew();
var tasks = Enumerable.Range(0, requestCount).Select(async _ =>
{
    await gate.Task;
    using var response = await http.PostAsJsonAsync(endpoint, body);
    var text = await response.Content.ReadAsStringAsync();
    return (Status: (int)response.StatusCode, Body: text);
}).ToArray();

gate.SetResult();
var results = await Task.WhenAll(tasks);
timer.Stop();

foreach (var group in results.GroupBy(x => x.Status).OrderBy(x => x.Key))
    Console.WriteLine($"HTTP {group.Key}: {group.Count()}");
Console.WriteLine($"Total: {requestCount}; Time: {timer.ElapsedMilliseconds} ms");
foreach (var failure in results.Where(x => x.Status != 201).Take(5))
    Console.WriteLine($"Failure HTTP {failure.Status}: {failure.Body}");

Console.WriteLine("Expected after fix: 1 order/201, 49 responses/422, stock=0.");

# part 2 LoadTesterCode

هذا الاختبار يستخدم 5 عملاء، ويرسل من كل عميل طلبات على 20 جولة، مع تشغيل طلبات العملاء الخمسة بالتزامن في كل جولة.
الهدف هو التأكد من أن عدّاد أرقام الطلبات يولّد رقمًا مميزًا لكل طلب، دون تكرار، حتى مع وجود طلبات متزامنة.


using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;

const string baseUrl = "https://localhost:7195";
const string orderEndpoint = "/api/v1/orders";
const string addCartLineEndpoint = "/api/v1/carts/lines"; // Adjust to your CartController route if needed.
const int rounds = 20;
const int storeId = 273;
const int productId = 160021;
const int quantity = 1;

Console.WriteLine("=== PART 2: ORDER COUNTER TEST ===");
Console.WriteLine("Need 5 customer tokens and their own address IDs. Stock should be at least 1000.");
var customers = new List<(string Token, int AddressId)>();
for (int i = 1; i <= 5; i++)
{
    Console.Write($"Customer {i} JWT: ");
    var token = Console.ReadLine()?.Trim() ?? "";
    Console.Write($"Customer {i} addressId: ");
    if (!int.TryParse(Console.ReadLine(), out int addressId) || string.IsNullOrWhiteSpace(token))
    {
        Console.WriteLine("Invalid token/address.");
        return;
    }
    customers.Add((token, addressId));
}

using var handler = new HttpClientHandler
{
    ServerCertificateCustomValidationCallback =
        HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
};
using var http = new HttpClient(handler) { BaseAddress = new Uri(baseUrl) };

async Task AddLineAsync((string Token, int AddressId) customer)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, addCartLineEndpoint);
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", customer.Token);
    request.Content = JsonContent.Create(new { productId, quantity, optionIds = Array.Empty<int>() });
    using var response = await http.SendAsync(request);
    if (!response.IsSuccessStatusCode)
        throw new InvalidOperationException($"Add cart line failed: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
}

async Task<int> PlaceAsync((string Token, int AddressId) customer)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, orderEndpoint);
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", customer.Token);
    request.Content = JsonContent.Create(new
    {
        storeId,
        addressId = customer.AddressId,
        paymentMethod = 0,
        items = new[] { new { productId, quantity } }
    });
    using var response = await http.SendAsync(request);
    var text = await response.Content.ReadAsStringAsync();
    Console.WriteLine($"HTTP {(int)response.StatusCode}: {text}");
    return (int)response.StatusCode;
}

var timer = Stopwatch.StartNew();
var successes = 0;
var failures = 0;
for (int round = 1; round <= rounds; round++)
{
    Console.WriteLine($"Round {round}/{rounds}");
    foreach (var customer in customers)
        await AddLineAsync(customer);

    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var tasks = customers.Select(async customer =>
    {
        await gate.Task;
        return await PlaceAsync(customer);
    }).ToArray();
    gate.SetResult();
    var codes = await Task.WhenAll(tasks);
    successes += codes.Count(x => x == 201);
    failures += codes.Length - codes.Count(x => x == 201);
}
timer.Stop();
Console.WriteLine($"Orders expected: 100; successful: {successes}; failed: {failures}; time: {timer.ElapsedMilliseconds} ms");
Console.WriteLine("Check DB: 100 orders and 100 distinct counter suffixes.");

# part 3 LoadTesterCode


OTP Concurrency
وصف الاختبار:

الهدف هو التأكد من أن عدّاد المحاولات الخاطئة يتم تحديثه بشكل صحيح عند التزامن،
وأن المحاولات المتزامنة لا تتجاوز الحد المسموح. بعد ذلك يجرب الرمز الصحيح للتأكد من أن الرمز أصبح غير صالح بعد تجاوز الحد.
هذا الاختبار يرسل 50 محاولة تحقق خاطئة لرمز OTP نفسه في الوقت ذاته. 

using System.Diagnostics;
using System.Net.Http.Json;

const string baseUrl = "https://localhost:7195";
const string verifyEndpoint = "/api/v1/auth/verify-otp";
const int attemptCount = 50;

Console.WriteLine("=== PART 3: OTP CONCURRENCY ===");
Console.WriteLine("Request a fresh OTP first, then get its OTP ID and code from your development log/database.");
Console.Write("OTP ID: ");
if (!int.TryParse(Console.ReadLine(), out int otpId)) return;
Console.Write("Correct code: ");
var correctCode = Console.ReadLine()?.Trim() ?? "";
Console.Write("Wrong code (must differ): ");
var wrongCode = Console.ReadLine()?.Trim() ?? "";
if (correctCode.Length == 0 || wrongCode.Length == 0 || correctCode == wrongCode) return;

using var handler = new HttpClientHandler
{
    ServerCertificateCustomValidationCallback =
        HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
};
using var http = new HttpClient(handler) { BaseAddress = new Uri(baseUrl) };

async Task<(int Status, string Body)> VerifyAsync(string code)
{
    using var response = await http.PostAsJsonAsync(
        verifyEndpoint, new { otpId, code });
    return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
}

Console.WriteLine("Experiment A: 50 concurrent wrong guesses.");
var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var timer = Stopwatch.StartNew();
var tasks = Enumerable.Range(0, attemptCount).Select(async _ =>
{
    await gate.Task;
    return await VerifyAsync(wrongCode);
}).ToArray();
gate.SetResult();
var results = await Task.WhenAll(tasks);
timer.Stop();
foreach (var group in results.GroupBy(x => x.Status).OrderBy(x => x.Key))
    Console.WriteLine($"HTTP {group.Key}: {group.Count()}");
Console.WriteLine($"Time: {timer.ElapsedMilliseconds} ms");

Console.WriteLine("After the 50 wrong attempts, submit the correct code once; expected HTTP 401.");
var final = await VerifyAsync(correctCode);
Console.WriteLine($"Correct-code result: HTTP {final.Status}");
Console.WriteLine(final.Body);
Console.WriteLine("Experiment B: create a fresh OTP, then run two concurrent VerifyAsync calls with the correct code.");

# part 4 LoadTesterCode

Refresh Token Race
وصف الاختبار:
الهدف هو التأكد من أن النظام لا يسمح باستخدام الرمز القديم مرتين بالتزامن؛
هذا الاختبار يرسل طلبَي Refresh في نفس الوقت باستخدام Refresh Token واحد صالح وغير مستخدم.
المتوقع أن تنجح عملية واحدة فقط، بينما تفشل الثانية لأن الرمز استُخدم بالفعل


using System.Diagnostics;
using System.Net.Http.Json;

const string baseUrl = "https://localhost:7195";
const string refreshEndpoint = "/api/v1/auth/refresh";

Console.WriteLine("=== PART 4: REFRESH TOKEN RACE ===");
Console.Write("Refresh token (valid, unused): ");
var refreshToken = Console.ReadLine()?.Trim() ?? "";
if (string.IsNullOrWhiteSpace(refreshToken)) return;

using var handler = new HttpClientHandler
{
    ServerCertificateCustomValidationCallback =
        HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
};
using var http = new HttpClient(handler) { BaseAddress = new Uri(baseUrl) };

async Task<(int Status, string Body)> RefreshAsync()
{
    using var response = await http.PostAsJsonAsync(refreshEndpoint, new { refreshToken });
    return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
}

var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var timer = Stopwatch.StartNew();
var tasks = Enumerable.Range(0, 2).Select(async _ =>
{
    await gate.Task;
    return await RefreshAsync();
}).ToArray();
gate.SetResult();
var results = await Task.WhenAll(tasks);
timer.Stop();

for (int i = 0; i < results.Length; i++)
{
    Console.WriteLine($"Request {i + 1}: HTTP {results[i].Status}");
    Console.WriteLine(results[i].Body);
}
Console.WriteLine($"Time: {timer.ElapsedMilliseconds} ms");
Console.WriteLine("Expected after fix: one successful refresh, one 401; the winner's new refresh token remains valid.");

# part 5 LoadTesterCode

وصف الاختبار:

هذا الاختبار يرسل 10 طلبات متزامنة لإنشاء الطلب نفسه، مع استخدام قيمة Idempotency-Key واحدة لجميع الطلبات. ثم يعيد إرسال طلبَين بالمفتاح نفسه بعد انتهاء المجموعة. الهدف هو التأكد من أن إعادة إرسال الطلب لا تنشئ طلبات مكررة، وأن جميع المحاولات ترجع إلى الطلب الأصلي نفسه.

using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;

const string baseUrl = "https://localhost:7195";
const string endpoint = "/api/v1/orders";
const int storeId = 267;
const int addressId = 140002;
const int productId = 160021;

Console.WriteLine("=== PART 5: IDEMPOTENCY TEST ===");
Console.WriteLine("Before running: stock >= 100 and customer's cart contains this product quantity 1.");
Console.Write("Customer JWT: ");
var token = Console.ReadLine()?.Trim() ?? "";
if (string.IsNullOrWhiteSpace(token)) return;

var key = $"day3-part5-{Guid.NewGuid()}";
Console.WriteLine($"Idempotency-Key: {key}");

using var handler = new HttpClientHandler
{
    ServerCertificateCustomValidationCallback =
        HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
};
using var http = new HttpClient(handler) { BaseAddress = new Uri(baseUrl) };

var body = new
{
    storeId,
    addressId,
    paymentMethod = 0,
    items = new[] { new { productId, quantity = 1 } }
};

async Task<(int Status, string Body)> SendAsync()
{
    using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    request.Headers.Add("Idempotency-Key", key);
    request.Content = JsonContent.Create(body);
    using var response = await http.SendAsync(request);
    return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
}

var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var timer = Stopwatch.StartNew();
var tasks = Enumerable.Range(0, 10).Select(async _ =>
{
    await gate.Task;
    return await SendAsync();
}).ToArray();
gate.SetResult();
var results = await Task.WhenAll(tasks);
timer.Stop();

foreach (var group in results.GroupBy(x => x.Status).OrderBy(x => x.Key))
    Console.WriteLine($"HTTP {group.Key}: {group.Count()}");
foreach (var result in results.Take(3))
    Console.WriteLine(result.Body);
Console.WriteLine($"Concurrent batch time: {timer.ElapsedMilliseconds} ms");

Console.WriteLine("Now send two late repeats with the SAME key; expected: same original Order ID.");
for (int i = 1; i <= 2; i++)
{
    var late = await SendAsync();
    Console.WriteLine($"Late repeat {i}: HTTP {late.Status}");
    Console.WriteLine(late.Body);
}


# part 6 LoadTesterCode

وصف الاختبار:

هذا الاختبار يستخدم عميلَين يرسلان طلبات متزامنة تحتوي على المنتجين نفسيهما، لكن بترتيب مختلف داخل كل طلب. يكرر الاختبار ذلك 20 مرة. الهدف هو الضغط على مسار إنشاء الطلبات ومراقبة ما إذا كان SQL Server ينتج Deadlock، والتأكد من أن معالجة التزامن تمنع فشل الطلبات بسبب ترتيب الوصول المختلف إلى المنتجات.

using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;

const string baseUrl = "https://localhost:7195";
const string endpoint = "/api/v1/orders";

const int pairCount = 20;

const int storeId = 267;

const int customerAId = 100004;
const int addressAId = 140001;

const int customerBId = 100005;
const int addressBId = 140002;

const int productP1 = 160915;
const int productP2 = 175415;

Console.WriteLine("=== PART 6: DEADLOCK TEST ===");
Console.WriteLine("Enter a valid JWT for each customer.");
Console.WriteLine();

Console.Write("Customer A (100004) token: ");
string customerAToken = Console.ReadLine()?.Trim() ?? "";

Console.Write("Customer B (100005) token: ");
string customerBToken = Console.ReadLine()?.Trim() ?? "";

if (string.IsNullOrWhiteSpace(customerAToken) ||
    string.IsNullOrWhiteSpace(customerBToken))
{
    Console.WriteLine("Tokens cannot be empty.");
    return;
}

using var clientA = CreateClient(customerAToken);
using var clientB = CreateClient(customerBToken);

int successfulOrders = 0;
int failedOrders = 0;

var totalTimer = Stopwatch.StartNew();

for (int pair = 1; pair <= pairCount; pair++)
{
    Console.WriteLine();
    Console.WriteLine($"===== PAIR {pair}/{pairCount} =====");

    var requestA = new
    {
        storeId,
        addressId = addressAId,
        paymentMethod = 0,
        items = new[]
        {
            new { productId = productP1, quantity = 1 },
            new { productId = productP2, quantity = 1 }
        }
    };

    var requestB = new
    {
        storeId,
        addressId = addressBId,
        paymentMethod = 0,
        items = new[]
        {
            new { productId = productP2, quantity = 1 },
            new { productId = productP1, quantity = 1 }
        }
    };

    var taskA = SendOrderAsync(clientA, requestA, "Customer A");
    var taskB = SendOrderAsync(clientB, requestB, "Customer B");

    var results = await Task.WhenAll(taskA, taskB);

    foreach (var result in results)
    {
        if (result.Success)
            successfulOrders++;
        else
            failedOrders++;
    }
}

totalTimer.Stop();

Console.WriteLine();
Console.WriteLine("===== SUMMARY =====");
Console.WriteLine($"Total pairs: {pairCount}");
Console.WriteLine($"Total requests: {pairCount * 2}");
Console.WriteLine($"Successful orders: {successfulOrders}");
Console.WriteLine($"Failed orders: {failedOrders}");
Console.WriteLine($"Total time: {totalTimer.ElapsedMilliseconds} ms");

Console.WriteLine();
Console.WriteLine("Check the API logs for SQL Server deadlock error 1205.");

static HttpClient CreateClient(string token)
{
    var client = new HttpClient
    {
        BaseAddress = new Uri(baseUrl)
    };

    client.DefaultRequestHeaders.Authorization =
        new AuthenticationHeaderValue("Bearer", token);

    return client;
}

static async Task<(bool Success, string Message)> SendOrderAsync(
    HttpClient client,
    object requestBody,
    string customerName)
{
    var timer = Stopwatch.StartNew();

    try
    {
        using var response = await client.PostAsJsonAsync(
            endpoint,
            requestBody);

        timer.Stop();

        string responseBody =
            await response.Content.ReadAsStringAsync();

        bool success = response.IsSuccessStatusCode;

        Console.WriteLine(
            $"{customerName} | " +
            $"HTTP {(int)response.StatusCode} | " +
            $"{timer.ElapsedMilliseconds} ms");

        if (!success)
        {
            Console.WriteLine($"Response: {responseBody}");
        }

        return (success, responseBody);
    }
    catch (Exception ex)
    {
        timer.Stop();

        Console.WriteLine(
            $"{customerName} | EXCEPTION | " +
            $"{timer.ElapsedMilliseconds} ms");

        Console.WriteLine(ex.Message);

        return (false, ex.Message);
    }
}
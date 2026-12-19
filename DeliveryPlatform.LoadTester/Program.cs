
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

Console.Write($"Customer A ({customerAId}) token: ");
string customerAToken = Console.ReadLine()?.Trim() ?? "";

Console.Write($"Customer B ({customerBId}) token: ");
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

    // إرسال الطلبين بالتزامن.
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

static async Task<(bool Success, string Message)> SendOrderAsync( HttpClient client,object requestBody, string customerName)
{
    var timer = Stopwatch.StartNew();

    try
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            endpoint);

        // إنشاء مفتاح GUID مستقل لكل طلب.
        string idempotencyKey = Guid.NewGuid().ToString();

        request.Headers.Add(
            "Idempotency-Key",
            idempotencyKey);

        request.Content = JsonContent.Create(requestBody);

        using var response = await client.SendAsync(request);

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
    Console.WriteLine("\nPress any key to exit...");
    Console.ReadKey();
}

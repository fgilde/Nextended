// The API of the Midway sample. Every address comes from the app host's service discovery variables
// (services__<name>__http__0), which Midway's hosting package points at Midway.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpClient();
var app = builder.Build();

string Service(string name) => app.Configuration[$"services:{name}:http:0"]
                               ?? throw new InvalidOperationException($"no service discovery entry for '{name}'");

var orders = new List<Order> { new(1, "demo", 2) };

app.MapGet("/orders", () => orders);
app.MapGet("/orders/slow", () => orders); // Midway delays this one by rule

app.MapPost("/orders", async (Order order, IHttpClientFactory http) =>
{
    orders.Add(order);
    // A webhook into Midway's capture listener: recorded, answered with 202, delivered nowhere.
    await http.CreateClient().PostAsJsonAsync($"{Service("webhooks")}/order-created", order);
    return Results.Created($"/orders/{order.Id}", order);
});

app.MapGet("/prices/{sku}", (string sku) => new { sku, price = 12.50m, currency = "EUR", mocked = false }); // Midway mocks this

// Through Midway's route to the intercepted external service.
app.MapGet("/external", async (IHttpClientFactory http) => await http.CreateClient().GetStringAsync($"{Service("httpbin")}/get"));

// No service discovery at all: HTTP_PROXY sends this through Midway's forward proxy.
app.MapGet("/outbound", async (IHttpClientFactory http) => (await http.CreateClient().GetAsync("http://example.com/")).StatusCode.ToString());

app.Run();

internal sealed record Order(int Id, string Sku, int Quantity);

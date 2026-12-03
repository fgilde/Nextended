// The frontend of the Midway sample: calls the API, which the app host routes through Midway
// (WithProxiedReference), so every call below shows up in Midway's UI.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpClient("api", client =>
    client.BaseAddress = new Uri(builder.Configuration["services:api:http:0"]
                                 ?? throw new InvalidOperationException("no service discovery entry for 'api'")));
var app = builder.Build();

app.MapGet("/", async (IHttpClientFactory http) =>
{
    var api = http.CreateClient("api");
    return new
    {
        orders = await api.GetStringAsync("/orders"),
        price = await api.GetStringAsync("/prices/demo"),
        external = (await api.GetAsync("/external")).StatusCode.ToString(),
        outbound = await api.GetStringAsync("/outbound"),
    };
});

app.MapGet("/order", async (IHttpClientFactory http) =>
    (await http.CreateClient("api").PostAsJsonAsync("/orders", new { id = Random.Shared.Next(2, 1000), sku = "demo", quantity = 1 })).StatusCode.ToString());

app.MapGet("/slow", async (IHttpClientFactory http) => await http.CreateClient("api").GetStringAsync("/orders/slow"));

app.Run();

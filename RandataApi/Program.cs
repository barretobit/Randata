using System.Globalization;
using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using RandataApi;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Services;
using Scalar.AspNetCore;

// Numbers and dates look the same whatever the language of the server.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;

DapperSetup.Configure();

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOptions<RandataOptions>()
    .BindConfiguration(RandataOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();

builder.Services.AddSingleton<Database>();
builder.Services.AddSingleton<PriceStore>();
builder.Services.AddSingleton<AssetStore>();
builder.Services.AddSingleton<DividendStore>();
builder.Services.AddSingleton<LogStore>();
builder.Services.AddSingleton<HomeStore>();

builder.Services.AddSingleton<AssetCatalog>();
builder.Services.AddSingleton<PriceCache>();
builder.Services.AddSingleton<DocumentCache>();
builder.Services.AddSingleton<HistoryDocuments>();
builder.Services.AddSingleton<MarketOverview>();
builder.Services.AddSingleton<LatestPrices>();
builder.Services.AddSingleton<DataHealth>();
builder.Services.AddSingleton<DataLoader>();
builder.Services.AddHostedService(services => services.GetRequiredService<DataLoader>());

builder.Services.AddSingleton<JobLog>();
builder.Services.AddSingleton<SymbolIngestion>();
builder.Services.AddSingleton<BulkJobs>();
builder.Services.AddSingleton<AssetEditor>();
builder.Services.AddSingleton<ConnectionCheck>();
builder.Services.AddHostedService<NightlyIngestion>();

builder.Services.AddSingleton<YahooClient>();
builder.Services.AddSingleton(_ =>
{
    var httpClient = new HttpClient(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    })
    {
        BaseAddress = new Uri("https://query1.finance.yahoo.com/"),
        Timeout = TimeSpan.FromSeconds(30),
    };
    // Yahoo refuses clients that do not look like a browser.
    httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0");
    return httpClient;
});

builder.Services
    .AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
        options.JsonSerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        options.JsonSerializerOptions.Converters.Add(new DatabaseDateTimeConverter());
    })
    .ConfigureApiBehaviorOptions(options => options.InvalidModelStateResponseFactory = context =>
        new UnprocessableEntityObjectResult(new ErrorResponse(context.ModelState
            .Where(entry => entry.Value!.Errors.Count > 0)
            .Select(entry => new { Loc = new[] { entry.Key }, Msg = entry.Value!.Errors[0].ErrorMessage }))));
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddOpenApi("openapi", options => options.AddDocumentTransformer<AdminKeyDocumentTransformer>());
builder.Services.AddResponseCompression(options => options.EnableForHttps = true);

// Safe for any website: the API uses no cookies.
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .AllowAnyOrigin().AllowAnyHeader().WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")));

var app = builder.Build();

app.UseCors();
app.UseResponseCompression();
app.UseExceptionHandler(_ => { });
app.UseStatusCodePages(context =>
{
    // Answers without a body, such as an unknown address.
    var response = context.HttpContext.Response;
    return response.WriteAsJsonAsync(new ErrorResponse(ReasonPhrases.GetReasonPhrase(response.StatusCode)));
});
app.MapControllers();
app.MapOpenApi("/{documentName}.json");
app.MapScalarApiReference("/docs", options => options
    .WithOpenApiRoutePattern("/{documentName}.json").AddDocument("openapi")
    .HideModels().HideClientButton().HideDeveloperTools().HideOpenInAiLinks().DisableAgent().DisableMcp());

// Before the first request, so nobody sees an empty catalog.
await app.Services.GetRequiredService<DataLoader>().LoadAsync();

app.Run();

// Visible to the tests.
public partial class Program;

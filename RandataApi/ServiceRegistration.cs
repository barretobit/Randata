using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using RandataApi.Data;
using RandataApi.Infrastructure;
using RandataApi.Services;

namespace RandataApi;

public static class ServiceRegistration
{
    /// <summary>The largest legitimate body is one new asset, far below this.</summary>
    private const int MaxRequestBodyBytes = 1024 * 1024;

    public static IServiceCollection AddRandataServices(this IServiceCollection services)
    {
        services.AddOptions<RandataOptions>()
            .BindConfiguration(RandataOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();

        services.AddDataStores();
        services.AddMemoryData();
        services.AddIngestion();
        services.AddRequestLog();
        return services;
    }

    /// <summary>Controllers, errors, limits and the documentation.</summary>
    public static IServiceCollection AddRandataWeb(this IServiceCollection services)
    {
        services
            .AddControllers(options => options.Filters.Add(new RequestSizeLimitAttribute(MaxRequestBodyBytes)))
            .AddJsonOptions(options =>
            {
                options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                options.JsonSerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
                options.JsonSerializerOptions.Converters.Add(new DatabaseDateTimeConverter());
            })
            .ConfigureApiBehaviorOptions(options => options.InvalidModelStateResponseFactory = DescribeInvalidInput);
        services.AddExceptionHandler<ApiExceptionHandler>();
        services.AddRateLimiter(RateLimits.Configure);
        services.AddOpenApi("openapi", options => options.AddDocumentTransformer<AdminKeyDocumentTransformer>());
        services.AddResponseCompression(options => options.EnableForHttps = true);

        // Safe for any website: the API uses no cookies.
        services.AddCors(options => options.AddDefaultPolicy(policy => policy
            .AllowAnyOrigin().AllowAnyHeader().WithMethods("GET", "POST", "PATCH")));
        return services;
    }

    private static void AddDataStores(this IServiceCollection services)
    {
        services.AddSingleton<Database>();
        services.AddSingleton<PriceStore>();
        services.AddSingleton<AssetStore>();
        services.AddSingleton<DividendStore>();
        services.AddSingleton<LogStore>();
        services.AddSingleton<RequestLogStore>();
    }

    private static void AddMemoryData(this IServiceCollection services)
    {
        services.AddSingleton<AssetCatalog>();
        services.AddSingleton<PriceCache>();
        services.AddSingleton<DocumentCache>();
        services.AddSingleton<HistoryDocuments>();
        services.AddSingleton<HistoryStream>();
        services.AddSingleton<MarketOverview>();
        services.AddSingleton<LatestPrices>();
        services.AddSingleton<DataHealth>();
        services.AddSingleton<DataLoader>();
        services.AddHostedService(provider => provider.GetRequiredService<DataLoader>());
    }

    private static void AddIngestion(this IServiceCollection services)
    {
        services.AddSingleton<JobLog>();
        services.AddSingleton<SymbolIngestion>();
        services.AddSingleton<BulkJobs>();
        services.AddSingleton<AssetEditor>();
        services.AddSingleton<ConnectionCheck>();
        services.AddHostedService<NightlyIngestion>();

        services.AddSingleton<YahooClient>();
        services.AddSingleton(_ =>
        {
            var httpClient = CreateHttpClient("https://query1.finance.yahoo.com/", timeoutSeconds: 30);
            // Yahoo refuses clients that do not look like a browser.
            httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0");
            return httpClient;
        });
    }

    private static void AddRequestLog(this IServiceCollection services)
    {
        services.AddSingleton(provider => ActivatorUtilities.CreateInstance<VisitorLocations>(
            provider, CreateHttpClient("https://ipwho.is/", timeoutSeconds: 5)));
        services.AddSingleton<RequestLogWriter>();
        services.AddHostedService(provider => provider.GetRequiredService<RequestLogWriter>());
    }

    private static HttpClient CreateHttpClient(string address, int timeoutSeconds) =>
        new(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        })
        {
            BaseAddress = new Uri(address),
            Timeout = TimeSpan.FromSeconds(timeoutSeconds),
        };

    private static UnprocessableEntityObjectResult DescribeInvalidInput(ActionContext context) =>
        new(new ErrorResponse(context.ModelState
            .Where(entry => entry.Value!.Errors.Count > 0)
            .Select(entry => new { Loc = new[] { entry.Key }, Msg = entry.Value!.Errors[0].ErrorMessage })));
}

using System.Globalization;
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
builder.Services.AddRandataServices();
builder.Services.AddRandataWeb();

var app = builder.Build();

// The order matters: every step also sees the answers of the steps below it.
app.UseHsts();
app.UseSecurityHeaders();
app.UseCors(); // Above the limits, so websites can read a refusal too.
app.UseRateLimiter();
app.UseMiddleware<RequestLogMiddleware>();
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

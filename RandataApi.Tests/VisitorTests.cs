using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RandataApi.Infrastructure;
using RandataApi.Services;

namespace RandataApi.Tests;

public sealed class RateLimitTests : IDisposable
{
    private readonly WebApplicationFactory<Program> api = new ApiTests.ApiFactory().WithWebHostBuilder(builder =>
    {
        builder.UseSetting("Randata:RequestsPerMinute", "3");
        builder.UseSetting("Randata:ChangesPerMinute", "1");
    });

    public void Dispose() => api.Dispose();

    [Fact]
    public async Task Too_many_requests_are_refused_with_an_answer_that_websites_can_read()
    {
        for (var number = 0; number < 3; number++) Assert.Equal(200, (await SendAsync("1.2.3.4")).StatusCode);

        var refusal = await SendAsync("1.2.3.4");

        Assert.Equal(429, refusal.StatusCode);
        Assert.InRange(int.Parse(refusal.Headers.RetryAfter!), 1, 60);
        Assert.Equal("*", refusal.Headers.AccessControlAllowOrigin);
        Assert.Equal("""{"detail":"Too many requests. Please slow down."}""", await new StreamReader(refusal.Body).ReadToEndAsync());
    }

    [Fact]
    public async Task Every_visitor_has_an_own_limit()
    {
        for (var number = 0; number < 4; number++) await SendAsync("1.2.3.4");

        Assert.Equal(200, (await SendAsync("1.2.3.5")).StatusCode);
    }

    [Fact]
    public async Task The_addresses_of_one_ipv6_connection_are_one_visitor()
    {
        for (var number = 1; number <= 3; number++) await SendAsync($"2001:db8:1:1::{number}");

        Assert.Equal(429, (await SendAsync("2001:db8:1:1:ffff::1")).StatusCode);
        Assert.Equal(200, (await SendAsync("2001:db8:1:2::1")).StatusCode);
    }

    [Fact]
    public async Task Changes_have_a_lower_limit_of_their_own()
    {
        Assert.Equal(403, (await SendAsync("1.2.3.4", "POST", "/finance/admin/ingest-daily")).StatusCode);
        Assert.Equal(429, (await SendAsync("1.2.3.4", "POST", "/finance/admin/ingest-daily")).StatusCode);
        Assert.Equal(200, (await SendAsync("1.2.3.4")).StatusCode);
    }

    private async Task<HttpResponse> SendAsync(string address, string method = "GET", string path = "/health") =>
        (await api.Server.SendAsync(context =>
        {
            context.Request.Method = method;
            context.Request.Path = path;
            context.Request.Headers.Origin = "https://website.example";
            context.Connection.RemoteIpAddress = IPAddress.Parse(address);
        })).Response;
}

public sealed class RequestSourceTests
{
    [Theory]
    [InlineData("https://barretobit.github.io", "", "https://barretobit.github.io")]
    [InlineData("", "https://barretobit.github.io/LibertyFinance/app.html?x=1", "https://barretobit.github.io")]
    [InlineData("http://localhost:8765", "https://other.example/", "http://localhost:8765")]
    [InlineData("null", "", null)] // a page opened from a file
    [InlineData("", "", null)]
    [InlineData("nonsense", "file:///C:/page.html", null)]
    public void The_source_is_the_website_without_the_page(string origin, string referer, string? expected) =>
        Assert.Equal(expected, RequestLogMiddleware.SourceOf(new HeaderDictionary { ["Origin"] = origin, ["Referer"] = referer }));

    [Theory]
    [InlineData("203.0.113.77", "203.0.113.0")]
    [InlineData("2001:db8:1234:5678::1", "2001:db8:1234::")]
    public void A_network_does_not_reveal_the_address(string address, string expected) =>
        Assert.Equal(IPAddress.Parse(expected), ClientAddress.NetworkOf(IPAddress.Parse(address), ipv4Bits: 24, ipv6Bits: 48));
}

public sealed class VisitorLocationsTests
{
    private const string Zurich =
        """{"success":true,"country":"Switzerland","region":"Kanton Zurich","city":"Zurich","connection":{"org":"Example Telecom","isp":"Example"}}""";

    private readonly FakeLocationService service = new();

    [Fact]
    public async Task A_network_is_asked_for_once_and_without_the_full_address()
    {
        var locations = CreateLocations();

        var first = await locations.FindAsync("203.0.113.77", CancellationToken.None);
        var neighbour = await locations.FindAsync("203.0.113.78", CancellationToken.None);

        Assert.Equal(new VisitorLocation("Switzerland", "Kanton Zurich", "Zurich", "Example Telecom"), first);
        Assert.Equal(first, neighbour);
        Assert.Equal(["/203.0.113.0"], service.RequestedPaths);
    }

    [Fact]
    public async Task An_address_without_a_place_is_no_failure()
    {
        service.Body = """{"success":false,"message":"Reserved range"}""";
        var locations = CreateLocations();

        Assert.Null(await locations.FindAsync("192.168.1.5", CancellationToken.None));
        service.Body = Zurich;
        Assert.NotNull(await locations.FindAsync("203.0.113.77", CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "{}")]
    [InlineData(HttpStatusCode.OK, "<html>")]
    public async Task After_a_failure_the_service_is_left_alone(HttpStatusCode status, string body)
    {
        (service.Status, service.Body) = (status, body);
        var locations = CreateLocations();

        Assert.Null(await locations.FindAsync("203.0.113.77", CancellationToken.None));
        Assert.Null(await locations.FindAsync("198.51.100.1", CancellationToken.None));

        Assert.Single(service.RequestedPaths);
    }

    [Fact]
    public async Task Nothing_is_asked_when_it_is_switched_off_or_the_address_is_unknown()
    {
        Assert.Null(await CreateLocations(enabled: false).FindAsync("203.0.113.77", CancellationToken.None));
        Assert.Null(await CreateLocations().FindAsync(null, CancellationToken.None));

        Assert.Empty(service.RequestedPaths);
    }

    private VisitorLocations CreateLocations(bool enabled = true) => new(
        new HttpClient(service) { BaseAddress = new Uri("https://locations.test/") },
        Options.Create(new RandataOptions { VisitorLocationsEnabled = enabled }), NullLogger<VisitorLocations>.Instance);

    private sealed class FakeLocationService : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public string Body { get; set; } = Zurich;

        public List<string> RequestedPaths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedPaths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Body, null, "application/json") });
        }
    }
}

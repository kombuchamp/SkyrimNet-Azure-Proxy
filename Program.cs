// SkyrimNet-Azure-Proxy
// Translates OpenRouter-compatible chat completion requests (sent by the SkyrimNet mod)
// into Azure OpenAI format, then streams the response back to the caller unchanged.
//
// Configuration: set ProxySettings:AzureOpenAiEndpoint in appsettings.json,
// or create appsettings.Local.json for local debugging.

using System.Net;
using SkyrimNet_Azure_Proxy;

var builder = WebApplication.CreateBuilder(args);

// appsettings.Local.json for local development
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);

// Bind and validate proxy config early so misconfiguration is caught at startup
var proxySettings = builder.Configuration
    .GetSection("ProxySettings")
    .Get<ProxySettings>() ?? new ProxySettings();

if (string.IsNullOrWhiteSpace(proxySettings.AzureOpenAiEndpoint) ||
    proxySettings.AzureOpenAiEndpoint.Contains("YOUR-RESOURCE"))
    throw new InvalidOperationException(
        "ProxySettings:AzureOpenAiEndpoint is not configured. " +
        "Set it in appsettings.json before running.");

builder.Services.Configure<ProxySettings>(builder.Configuration.GetSection("ProxySettings"));

// Named HTTP client with decompression support for outbound calls to Azure OpenAI
builder.Services.AddHttpClient("azure")
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        AllowAutoRedirect = false
    });

builder.Services.AddSingleton<ProxyHandler>();

builder.WebHost.UseUrls(proxySettings.ListenUrl);

var app = builder.Build();

var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SkyrimNet-Azure-Proxy");
logger.LogInformation("Proxy starting — listening on {ListenUrl}", proxySettings.ListenUrl);
logger.LogInformation("Forwarding to: {Endpoint}", proxySettings.AzureOpenAiEndpoint);

// Main proxy route — accepts chat completions from SkyrimNet
app.MapPost("/v1/chat/completions", (HttpContext ctx, ProxyHandler handler) =>
    handler.ProxyChatCompletions(ctx));

// Health check
app.MapGet("/", () => Results.Text("Azure chat proxy is running."));

app.Run();
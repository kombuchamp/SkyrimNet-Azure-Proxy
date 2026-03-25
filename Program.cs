using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

Console.WriteLine("Starting Azure OpenAI proxy...");

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.UseUrls("http://127.0.0.1:5057");

builder.Services.AddHttpClient("azure")
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        AllowAutoRedirect = false
    });

var app = builder.Build();

var azureEndpoint = Environment.GetEnvironmentVariable("AZURE_OPENAI_ENDPOINT");

if (string.IsNullOrWhiteSpace(azureEndpoint))
{
    throw new InvalidOperationException("Missing required environment variable: AZURE_OPENAI_ENDPOINT");
}

app.MapPost("/v1/chat/completions", ProxyChatCompletions);

// Health check
app.MapGet("/", () => Results.Text("Azure chat proxy is running."));

app.Run();

async Task ProxyChatCompletions(HttpContext context, IHttpClientFactory httpClientFactory)
{
    JsonNode? inputJson;
    try
    {
        inputJson = await JsonNode.ParseAsync(context.Request.Body);
    }
    catch (Exception ex)
    {
        context.Response.StatusCode = 400;
        await context.Response.WriteAsJsonAsync(new
        {
            error = new
            {
                message = "[Azure-Proxy] Invalid JSON in request body.",
                details = ex.Message
            }
        });
        return;
    }

    if (inputJson is not JsonObject root)
    {
        context.Response.StatusCode = 400;
        await context.Response.WriteAsJsonAsync(new
        {
            error = new
            {
                message = "[Azure-Proxy] JSON body must be an object."
            }
        });
        return;
    }

    Console.WriteLine($"Received request: {root.ToJsonString(new JsonSerializerOptions { WriteIndented = true })}");
    
    // Remove parameters unknown to Azure OpenAI that SkyrimNet sends
    RemoveIfPresent(root, "cache");
    RemoveIfPresent(root, "route");
    RemoveIfPresent(root, "reasoning");
    RemoveIfPresent(root, "top_k");
    RemoveIfPresent(root, "provider");

    // Azure OpenAI uses "max_completion_tokens" instead of "max_tokens" 
    if (root.ContainsKey("max_tokens"))
    {
        var maxTokens = root["max_tokens"];
        root.Remove("max_tokens");
        root["max_completion_tokens"] = maxTokens;
    }

    var outboundJson = root.ToJsonString(new JsonSerializerOptions
    {
        WriteIndented = false
    });

    using var requestMessage = new HttpRequestMessage(HttpMethod.Post, azureEndpoint);
    requestMessage.Content = new StringContent(outboundJson, Encoding.UTF8, "application/json");

    bool wantsStreaming = IsStreamRequested(root);

    var incomingAuth = context.Request.Headers.Authorization.FirstOrDefault();
    if (string.IsNullOrEmpty(incomingAuth) || !incomingAuth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = 401;
        await context.Response.WriteAsJsonAsync(new
        {
            error = new
            {
                message = "[Azure-Proxy] Missing or invalid Authorization header. Expected: Bearer <api-key>"
            }
        });
        return;
    }

    var apiKey = incomingAuth["Bearer ".Length..];
    requestMessage.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

    var client = httpClientFactory.CreateClient("azure");

    HttpResponseMessage azureResponse;
    try
    {
        azureResponse = await client.SendAsync(
            requestMessage,
            wantsStreaming ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead,
            context.RequestAborted);
    }
    catch (Exception ex)
    {
        context.Response.StatusCode = 502;
        await context.Response.WriteAsJsonAsync(new
        {
            error = new
            {
                message = "[Azure-Proxy] Failed to reach Azure OpenAI.",
                details = ex.Message,
                endpoint = azureEndpoint
            }
        });
        return;
    }

    context.Response.StatusCode = (int)azureResponse.StatusCode;

    foreach (var header in azureResponse.Headers)
    {
        if (ShouldForwardHeader(header.Key))
            context.Response.Headers[header.Key] = header.Value.ToArray();
    }

    foreach (var header in azureResponse.Content.Headers)
    {
        if (ShouldForwardHeader(header.Key))
            context.Response.Headers[header.Key] = header.Value.ToArray();
    }

    context.Response.Headers.Remove("transfer-encoding");

    if (wantsStreaming)
    {
        await using var responseStream = await azureResponse.Content.ReadAsStreamAsync(context.RequestAborted);
        await responseStream.CopyToAsync(context.Response.Body, context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
        return;
    }

    var body = await azureResponse.Content.ReadAsByteArrayAsync(context.RequestAborted);
    await context.Response.Body.WriteAsync(body, context.RequestAborted);
}

static bool IsStreamRequested(JsonObject root)
{
    if (!root.TryGetPropertyValue("stream", out var streamNode) || streamNode is null)
        return false;

    try
    {
        return streamNode.GetValue<bool>();
    }
    catch
    {
        return false;
    }
}

static void RemoveIfPresent(JsonObject obj, string propertyName)
{
    if (obj.ContainsKey(propertyName))
        obj.Remove(propertyName);
}

static bool ShouldForwardHeader(string headerName)
{
    return !headerName.Equals("transfer-encoding", StringComparison.OrdinalIgnoreCase) &&
           !headerName.Equals("content-length", StringComparison.OrdinalIgnoreCase) &&
           !headerName.Equals("connection", StringComparison.OrdinalIgnoreCase) &&
           !headerName.Equals("host", StringComparison.OrdinalIgnoreCase);
}
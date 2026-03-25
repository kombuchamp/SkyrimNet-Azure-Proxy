using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace SkyrimNet_Azure_Proxy;

/// <summary>
/// Handles incoming chat completion requests: validates input, transforms the payload
/// via <see cref="RequestTransformer"/>, forwards it to Azure OpenAI, and streams
/// the response back to the caller unchanged.
/// </summary>
public class ProxyHandler(
    IHttpClientFactory httpClientFactory,
    IOptions<ProxySettings> settings,
    ILogger<ProxyHandler> logger)
{
    private static readonly JsonSerializerOptions CompactJson = new() { WriteIndented = false };
    private static readonly JsonSerializerOptions PrettyJson  = new() { WriteIndented = true };

    public async Task ProxyChatCompletions(HttpContext context)
    {
        // --- Parse request body ---
        JsonNode? inputJson;
        try
        {
            inputJson = await JsonNode.ParseAsync(context.Request.Body);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Failed to parse request body as JSON: {Error}", ex.Message);
            context.Response.StatusCode = 400;
            await context.Response.WriteAsJsonAsync(new
            {
                error = new { message = "[Azure-Proxy] Invalid JSON in request body.", details = ex.Message }
            });
            return;
        }

        if (inputJson is not JsonObject root)
        {
            logger.LogWarning("Request body was valid JSON but not a JSON object");
            context.Response.StatusCode = 400;
            await context.Response.WriteAsJsonAsync(new
            {
                error = new { message = "[Azure-Proxy] JSON body must be an object." }
            });
            return;
        }

        var model = root["model"]?.ToString() ?? "(unknown)";
        bool wantsStreaming = IsStreamRequested(root);

        logger.LogInformation("Request received — model: {Model}, streaming: {Streaming}", model, wantsStreaming);
        logger.LogDebug("Raw request body:\n{Body}", root.ToJsonString(PrettyJson));

        // --- Transform request (remove unsupported fields, rename params) ---
        var transform = RequestTransformer.Transform(root);
        if (transform.HasChanges)
            logger.LogDebug("Request transformed: {Changes}", transform);

        var outboundJson = root.ToJsonString(CompactJson);

        // --- Validate auth header ---
        var incomingAuth = context.Request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrEmpty(incomingAuth) || !incomingAuth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning("Request missing or invalid Authorization header");
            context.Response.StatusCode = 401;
            await context.Response.WriteAsJsonAsync(new
            {
                error = new { message = "[Azure-Proxy] Missing or invalid Authorization header. Expected: Bearer <api-key>" }
            });
            return;
        }

        var apiKey = incomingAuth["Bearer ".Length..];

        // --- Build and send upstream request ---
        using var requestMessage = new HttpRequestMessage(HttpMethod.Post, settings.Value.AzureOpenAiEndpoint);
        requestMessage.Content = new StringContent(outboundJson, Encoding.UTF8, "application/json");
        requestMessage.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        var client = httpClientFactory.CreateClient("azure");
        var stopwatch = Stopwatch.StartNew();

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
            logger.LogError(ex, "Failed to reach Azure OpenAI endpoint {Endpoint}", settings.Value.AzureOpenAiEndpoint);
            context.Response.StatusCode = 502;
            await context.Response.WriteAsJsonAsync(new
            {
                error = new
                {
                    message = "[Azure-Proxy] Failed to reach Azure OpenAI.",
                    details = ex.Message,
                    endpoint = settings.Value.AzureOpenAiEndpoint
                }
            });
            return;
        }

        stopwatch.Stop();
        logger.LogInformation(
            "Azure responded — status: {StatusCode}, duration: {ElapsedMs}ms",
            (int)azureResponse.StatusCode, stopwatch.ElapsedMilliseconds);

        // --- Forward response back to caller ---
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

        // Remove hop-by-hop header that would confuse the client if forwarded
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

    /// <summary>Returns true if the request has "stream": true.</summary>
    private static bool IsStreamRequested(JsonObject root)
    {
        if (!root.TryGetPropertyValue("stream", out var streamNode) || streamNode is null)
            return false;
        try { return streamNode.GetValue<bool>(); }
        catch { return false; }
    }

    /// <summary>
    /// Returns false for hop-by-hop headers that must not be forwarded between
    /// proxy and client (would corrupt framing or routing).
    /// </summary>
    private static bool ShouldForwardHeader(string headerName) =>
        !headerName.Equals("transfer-encoding", StringComparison.OrdinalIgnoreCase) &&
        !headerName.Equals("content-length",    StringComparison.OrdinalIgnoreCase) &&
        !headerName.Equals("connection",        StringComparison.OrdinalIgnoreCase) &&
        !headerName.Equals("host",              StringComparison.OrdinalIgnoreCase);
}

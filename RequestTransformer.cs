using System.Text.Json.Nodes;

namespace SkyrimNet_Azure_Proxy;

/// <summary>
/// Transforms incoming OpenRouter-compatible chat completion requests into a form
/// accepted by Azure OpenAI. All request modifications (field removals, renames)
/// are centralised here so the proxy is easy to extend.
/// </summary>
public static class RequestTransformer
{
    /// <summary>
    /// Fields sent by SkyrimNet / OpenRouter that Azure OpenAI does not recognise
    /// and will reject with HTTP 400. Add new unsupported fields here with a comment
    /// explaining why they are stripped.
    /// </summary>
    private static readonly string[] UnsupportedFields =
    [
        "cache",     // OpenRouter cache-control — not an OpenAI parameter
        "route",     // OpenRouter model-routing hint — not an OpenAI parameter
        "reasoning", // OpenRouter reasoning-token config — not an OpenAI parameter
        "top_k",     // Sampling parameter not supported by Azure OpenAI
        "provider",  // OpenRouter provider-selection object — not an OpenAI parameter
    ];

    /// <summary>
    /// Applies all necessary transformations to the request body in-place and returns
    /// a <see cref="TransformResult"/> describing what changed (useful for debug logging).
    /// </summary>
    public static TransformResult Transform(JsonObject root)
    {
        var removedFields = new List<string>();

        // Strip fields Azure OpenAI doesn't support
        foreach (var field in UnsupportedFields)
        {
            if (root.ContainsKey(field))
            {
                root.Remove(field);
                removedFields.Add(field);
            }
        }

        // Azure OpenAI uses "max_completion_tokens" instead of the legacy "max_tokens"
        bool renamedMaxTokens = false;
        if (root.ContainsKey("max_tokens"))
        {
            var value = root["max_tokens"];
            root.Remove("max_tokens");
            root["max_completion_tokens"] = value;
            renamedMaxTokens = true;
        }

        return new TransformResult(removedFields, renamedMaxTokens);
    }
}

/// <summary>
/// Describes the changes made to a request by <see cref="RequestTransformer.Transform"/>.
/// </summary>
public record TransformResult(List<string> RemovedFields, bool RenamedMaxTokens)
{
    public bool HasChanges => RemovedFields.Count > 0 || RenamedMaxTokens;

    public override string ToString()
    {
        if (!HasChanges) return "no changes";

        var parts = new List<string>();
        if (RemovedFields.Count > 0)
            parts.Add($"removed [{string.Join(", ", RemovedFields)}]");
        if (RenamedMaxTokens)
            parts.Add("max_tokens → max_completion_tokens");
        return string.Join("; ", parts);
    }
}

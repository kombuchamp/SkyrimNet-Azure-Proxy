namespace SkyrimNet_Azure_Proxy;

/// <summary>
/// Configuration settings for the proxy, bound from the "ProxySettings" section
/// of appsettings.json. Edit that file before running.
/// </summary>
public class ProxySettings
{
    /// <summary>
    /// Full Azure OpenAI chat completions endpoint URL, including path.
    /// Example: https://my-resource.openai.azure.com/openai/v1/chat/completions
    /// </summary>
    public string AzureOpenAiEndpoint { get; set; } = string.Empty;

    /// <summary>
    /// The URL the proxy listens on. Defaults to http://127.0.0.1:5057 (local-only).
    /// Change the host to 0.0.0.0 to accept connections from other machines.
    /// </summary>
    public string ListenUrl { get; set; } = "http://127.0.0.1:5057";
}

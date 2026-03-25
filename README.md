# SkyrimNet-Azure-Proxy

A lightweight HTTP proxy that bridges the [SkyrimNet](https://www.nexusmods.com/skyrimspecialedition/mods/118196) mod to [Azure OpenAI](https://azure.microsoft.com/en-us/products/ai-services/openai-service/).

SkyrimNet is designed to talk to [OpenRouter](https://openrouter.ai/). This proxy sits between SkyrimNet and Azure OpenAI, silently stripping OpenRouter-specific fields and translating the request format so Azure accepts it — no changes to the mod required.

```
SkyrimNet → http://127.0.0.1:5057/v1/chat/completions → [Proxy] → Azure OpenAI
```

## What It Does

- Removes fields Azure OpenAI doesn't support: `cache`, `route`, `reasoning`, `top_k`, `provider`
- Renames `max_tokens` → `max_completion_tokens` (Azure's current field name)
- Forwards the `Authorization: Bearer <key>` header unchanged — use your Azure OpenAI API key in SkyrimNet's API key field
- Streams responses back exactly as received (supports both streaming and non-streaming)

## Prerequisites

- [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (or the SDK if building from source)

## Configuration

Edit **`appsettings.json`** before running:

```json
{
  "ProxySettings": {
    "AzureOpenAiEndpoint": "https://YOUR-RESOURCE.openai.azure.com/openai/v1/chat/completions",
    "ListenUrl": "http://127.0.0.1:5057"
  }
}
```

| Setting | Description |
|---|---|
| `AzureOpenAiEndpoint` | Full URL to your Azure OpenAI chat completions endpoint. Find it in Azure Portal → your OpenAI resource → Keys and Endpoint. |
| `ListenUrl` | Address the proxy binds to. The default `127.0.0.1` accepts local connections only. Change to `http://0.0.0.0:5057` to accept connections from other machines. |

> **Note:** `appsettings.json` ships next to the exe, so running the proxy is just a matter of setting your endpoint and launching it — no environment variables needed.

Environment variables still work as overrides (standard ASP.NET Core config layering), e.g. `ProxySettings__AzureOpenAiEndpoint=https://...`.

## Running

```
SkyrimNet-Azure-Proxy.exe
```

Or from source:

```
dotnet run
```

The proxy will log its listen URL and configured endpoint on startup.

## Configuring SkyrimNet

In SkyrimNet's settings, point it at the proxy:

- **API Base URL**: `http://127.0.0.1:5057/v1`
- **API Key**: your Azure OpenAI API key

## API Endpoints

| Method | Path | Description |
|---|---|---|
| `POST` | `/v1/chat/completions` | Main proxy endpoint |
| `GET`  | `/`                    | Health check — returns plain text |

## Logging

By default the proxy logs at `Information` level. To see full request bodies and a breakdown of which fields were stripped on each request, set the log level to `Debug` in `appsettings.json`:

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Debug"
    }
  }
}
```

`Debug` is already enabled automatically when running in the `Development` environment (`ASPNETCORE_ENVIRONMENT=Development`).

## Extending

All request modifications live in [`RequestTransformer.cs`](RequestTransformer.cs).

**To strip a new unsupported field**, add its name to the `UnsupportedFields` array with a comment explaining why:

```csharp
private static readonly string[] UnsupportedFields =
[
    "cache",
    "route",
    // ...
    "new_field", // explanation of why Azure rejects it
];
```

**To rename a field**, add logic in the `Transform` method following the existing `max_tokens` → `max_completion_tokens` pattern.

**To add more complex transformations**, add a method to `RequestTransformer` and call it from `Transform`. The method should mutate the `JsonObject` in-place and report any changes via `TransformResult`.

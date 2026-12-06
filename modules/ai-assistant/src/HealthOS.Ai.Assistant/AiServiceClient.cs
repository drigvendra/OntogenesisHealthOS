using System.Buffers.Text;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace HealthOS.Ai.Assistant;

public sealed class AiServiceOptions
{
    /// <summary>Base URL of the internal ai-service, e.g. http://localhost:5090. Empty means AI is unavailable.</summary>
    public string? ServiceUrl { get; set; }

    /// <summary>Shared HS256 key (≥ 32 characters) used to sign request contexts; same value as HEALTHOS_AI_CONTEXT_SIGNING_KEY.</summary>
    public string? ContextSigningKey { get; set; }

    public int TimeoutSeconds { get; set; } = 20;

    public bool Configured => !string.IsNullOrWhiteSpace(ServiceUrl) && ContextSigningKey is { Length: >= 32 };
}

public sealed record AiSource(string Id, string Title, string Text);

public sealed record AiAnswerRequest(string Capability, string PromptId, string PromptVersion, string Question, IReadOnlyList<AiSource> Sources, int MaxOutputTokens = 512);

public sealed record AiAnswer(string Provider, string ModelId, string Text, IReadOnlyList<string> Citations, bool Refused, int InputTokens, int OutputTokens);

/// <summary>The AI service could not be reached, timed out, or failed.</summary>
public sealed class AiUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public interface IAiServiceClient
{
    bool Configured { get; }

    Task<AiAnswer> AnswerAsync(AiAnswerRequest request, Guid tenantId, Guid userId, CancellationToken cancellationToken);
}

/// <summary>
/// Calls ai-service with a short-lived signed request context (ADR-0005): who is asking, in which tenant,
/// and which single capability is allowed. The browser never talks to ai-service.
/// </summary>
internal sealed class AiServiceClient(HttpClient http, IOptions<AiServiceOptions> options, TimeProvider clock) : IAiServiceClient
{
    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    public const string Issuer = "healthos-core-api";
    public const string Audience = "healthos-ai-service";
    public static readonly TimeSpan ContextLifetime = TimeSpan.FromSeconds(60);

    public bool Configured => options.Value.Configured;

    public async Task<AiAnswer> AnswerAsync(AiAnswerRequest request, Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        var o = options.Value;
        if (!o.Configured)
        {
            throw new AiUnavailableException("The AI service is not configured.");
        }

        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(o.ServiceUrl!.TrimEnd('/') + "/"), "v1/answer"))
        {
            Content = JsonContent.Create(request, options: Json),
        };
        message.Headers.Add("X-HealthOS-Context", SignContext(o.ContextSigningKey!, tenantId, userId, request.Capability, clock.GetUtcNow()));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(o.TimeoutSeconds));
        try
        {
            using var response = await http.SendAsync(message, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new AiUnavailableException($"The AI service answered {(int)response.StatusCode}.");
            }

            return await response.Content.ReadFromJsonAsync<AiAnswer>(Json, timeout.Token).ConfigureAwait(false)
                   ?? throw new AiUnavailableException("The AI service returned an empty answer.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new AiUnavailableException("The AI service could not be reached.", ex);
        }
    }

    /// <summary>Compact HS256 JWT with the claims ai-service requires (iss, aud, sub, tid, iat, exp, scp).</summary>
    internal static string SignContext(string key, Guid tenantId, Guid userId, string capability, DateTimeOffset now)
    {
        var header = JsonSerializer.SerializeToUtf8Bytes(new { alg = "HS256", typ = "JWT" });
        var payload = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["iss"] = Issuer,
            ["aud"] = Audience,
            ["sub"] = userId.ToString(),
            ["tid"] = tenantId.ToString(),
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.Add(ContextLifetime).ToUnixTimeSeconds(),
            ["scp"] = new[] { capability },
        });
        var signingInput = Base64Url.EncodeToString(header) + "." + Base64Url.EncodeToString(payload);
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes(signingInput));
        return signingInput + "." + Base64Url.EncodeToString(signature);
    }
}

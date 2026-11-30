using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HsClassifier.Domain.Classification;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace HsClassifier.Infrastructure.Services;

/// <summary>AI proposal: generic BTKI-style terms + 4-digit headings. Never a final code.</summary>
public record TermSuggestion(List<string> Terms, List<string> Headings);

/// <summary>Suggestion is null when the AI answered but gave nothing usable; Unavailable = no key / error / timeout.</summary>
/// <remarks>Call is metadata for the usage log (tokens, HTTP status, short error code); optional so existing callers are unaffected.</remarks>
public record SuggestionResult(TermSuggestion? Suggestion, bool Unavailable, AiCallInfo? Call = null);

/// <summary>
/// Fallback when the DB search finds no heading for market/brand names ("handphone samsung").
/// Only translates wording to BTKI terminology; candidates are validated against the DB and the
/// final code still comes from KUM HS 1-6 (Req 7.2, 17.1). Provider (Groq/Gemini) is config-selectable.
/// </summary>
public interface ITermSuggester
{
    string Model { get; }
    Task<SuggestionResult> SuggestAsync(FactSet facts, CancellationToken ct = default);
}

/// <summary>Shared prompt, fact selection, and tolerant output parsing for every AI provider.</summary>
public static class TermSuggesterPrompt
{
    public const string System =
        "You map any imported/exported goods across ALL Indonesian BTKI / HS 2022 chapters (01-97: live animals, " +
        "fresh/chilled/frozen food, liquids, gases, chemicals/mixtures, textiles, metals, electronics, vehicles, machinery) " +
        "to official BTKI terminology. Ignore brand names and model numbers; pay attention to physical form (live, fresh, frozen, " +
        "liquid, powder, solid), chemical purity vs mixture, and primary function/use. " +
        "Return ONLY a JSON object: {\"terms\": [up to 5 generic terms as worded in BTKI, Indonesian and/or English], " +
        "\"headings\": [up to 3 four-digit HS headings, e.g. \"8517\"]}. " +
        "Never return 6- or 8-digit codes. If unsure, return fewer items.";

    private static readonly string[] GoodsFacts =
    [
        "commercial_name", "generic_name", "material", "form", "composition",
        "primary_function", "primary_use", "power_source", "mixture_composite",
        "bulk_unit", "used_condition", "supporting_documents",
    ];

    /// <summary>Only goods facts leave the server — no user or case data.</summary>
    public static string UserMessage(FactSet facts) => string.Join("\n", GoodsFacts
        .Select(f => (f, v: facts.GetValue(f)))
        .Where(x => !string.IsNullOrWhiteSpace(x.v))
        .Select(x => $"{x.f}: {x.v}"));

    private static readonly Regex HeadingFormat = new(@"^(\d{2})\.?(\d{2})$");

    /// <summary>Tolerant parse of model output; anything that is not a 4-digit heading is rejected.</summary>
    public static TermSuggestion? Parse(string? content) => Interpret(content).Suggestion;

    /// <summary>
    /// Reads the model text. <c>Unreadable</c> means the text holds no JSON object at all (for example a proxy's
    /// "quota exhausted" notice returned with HTTP 200), which is a failed call. A blank or empty answer is not.
    /// The JSON may sit inside a code fence or after a sentence.
    /// </summary>
    public static (TermSuggestion? Suggestion, bool Unreadable) Interpret(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return (null, false);
        var start = content.IndexOf('{');
        var end = content.LastIndexOf('}');
        if (start < 0 || end < start) return (null, true);
        try
        {
            using var doc = JsonDocument.Parse(content[start..(end + 1)]);
            List<string> Strings(string name) =>
                doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String)
                        .Select(e => e.GetString()!.Trim()).ToList()
                    : [];

            var terms = Strings("terms").Where(t => t.Length >= 3)
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
            var headings = Strings("headings")
                .Select(h => HeadingFormat.Match(h)).Where(m => m.Success)
                .Select(m => m.Groups[1].Value + m.Groups[2].Value)
                .Distinct().Take(3).ToList();

            return (terms.Count == 0 && headings.Count == 0 ? null : new TermSuggestion(terms, headings), false);
        }
        catch (JsonException) { return (null, true); }
    }
}

/// <summary>
/// Any OpenAI-compatible chat-completions endpoint. Defaults to Groq, but BaseUrl/Model/ApiKey are
/// config-driven so an OpenAI-compatible proxy (e.g. Dattio) works by changing config only.
/// </summary>
public class GroqTermSuggester(IConfiguration config, ILogger<GroqTermSuggester> logger, AiConfigService? aiConfig = null, HttpClient? http = null) : IAiProvider
{
    // 30s: proxy models (Dattio) can take ~13s; this call only runs when the DB search already failed.
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly HttpClient _http = http ?? SharedHttp;
    private const int AzureChatMaxCompletionTokens = 8192;

    private AiRuntimeConfig? Current => aiConfig?.GetCurrent();
    private bool IsAzureProvider => Current?.Provider == "azure";

    // Trailing-slash tolerant: accepts ".../v1" or ".../v1/"
    private string BaseUrl => IsAzureProvider
        ? Current!.AzureBaseUrl.TrimEnd('/')
        : (Current?.GroqBaseUrl ?? config["Groq:BaseUrl"] ?? AiConfigService.DefaultGroqBaseUrl).TrimEnd('/');
    private string Endpoint => $"{BaseUrl}/chat/completions";
    private string? ApiKey => IsAzureProvider
        ? Current!.AzureApiKey
        : (Current is not null ? Current.GroqApiKey : config["Groq:ApiKey"]);
    private bool IsAzure => IsAzureProvider
        || (Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri)
            && uri.Host.TrimEnd('.').EndsWith(".openai.azure.com", StringComparison.OrdinalIgnoreCase));

    public string Model => IsAzureProvider
        ? Current!.AzureModel
        : (Current?.GroqModel ?? config["Groq:Model"] ?? AiConfigService.DefaultGroqModel);
    public string ProviderName => IsAzure ? "azure-openai" : "openai-compatible";
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(BaseUrl);
    private string? Host => AiCall.HostOf(BaseUrl);

    /// <summary>Tiny chat request: checks key, model, and endpoint exactly as real use does.</summary>
    public async Task<AiProbeResult> ProbeAsync(CancellationToken ct = default)
    {
        var key = ApiKey;
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(BaseUrl))
            return new(false, 0, new(ProviderName, Host, null, AiCall.NoKey, null, null, null));

        var azure = IsAzure;
        var messages = new[] { new { role = "user", content = "ping" } };
        object payload = azure
            ? new { model = Model, max_completion_tokens = 256, messages }
            : new { model = Model, temperature = 0, max_tokens = 16, messages };
        var body = JsonSerializer.Serialize(payload);
        using var req = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return await AiCall.ProbeAsync(_http, req, ProviderName, Host, AiCall.OpenAiUsage, ct,
            azure ? LogAzureError : null);
    }

    public async Task<AiChatResult> ChatJsonAsync(string system, string user, CancellationToken ct = default)
    {
        var key = ApiKey;
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(BaseUrl))
        {
            logger.LogWarning("{Provider}:ApiKey not configured — AI requests unavailable.", ProviderName);
            return new(null, Unavailable: true, new(ProviderName, Host, null, AiCall.NoKey, null, null, null));
        }
        var messages = new object[]
        {
            new { role = "system", content = system },
            new { role = "user", content = user },
        };
        var azure = IsAzure;
        // response_format is a real-Groq feature; some proxies reject it. The prompt already forces JSON.
        object payload = azure
            ? new { model = Model, max_completion_tokens = AzureChatMaxCompletionTokens, stream = false, messages }
            : BaseUrl.Contains("api.groq.com", StringComparison.OrdinalIgnoreCase)
                ? new { model = Model, temperature = 0, stream = false, response_format = new { type = "json_object" }, messages }
                // stream=false: some routers (9router, ag/* models) answer with SSE chunks unless told not to
                : new { model = Model, temperature = 0, stream = false, messages };
        var body = JsonSerializer.Serialize(payload);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, Endpoint)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var res = await _http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
            {
                if (azure) LogAzureError(res, await res.Content.ReadAsStringAsync(ct));
                else logger.LogWarning("AI call ({BaseUrl}) failed with HTTP {Status}.", BaseUrl, (int)res.StatusCode);
                return new(null, Unavailable: true,
                    new(ProviderName, Host, (int)res.StatusCode, AiCall.HttpError((int)res.StatusCode), null, null, null));
            }
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var choice = doc.RootElement.GetProperty("choices")[0];
            var content = choice.GetProperty("message").GetProperty("content").GetString();
            var usage = AiCall.OpenAiUsage(doc.RootElement);
            if (azure && (string.IsNullOrWhiteSpace(content)
                || (choice.TryGetProperty("finish_reason", out var reason)
                    && reason.ValueKind == JsonValueKind.String && reason.GetString() != "stop")))
            {
                logger.LogWarning("Azure AI returned an incomplete or empty response.");
                return new(null, Unavailable: true,
                    new(ProviderName, Host, (int)res.StatusCode, AiCall.Parse, usage.Prompt, usage.Completion, usage.Total));
            }
            return new(content, Unavailable: false,
                new(ProviderName, Host, (int)res.StatusCode, null, usage.Prompt, usage.Completion, usage.Total));
        }
        catch (Exception ex) when (IsTransient(ex))
        {
            if (ct.IsCancellationRequested) throw;
            if (azure) logger.LogWarning("Azure AI call failed: {Error}", ex.GetType().Name);
            else logger.LogWarning("AI call ({BaseUrl}) failed: {Error}", BaseUrl, ex.GetType().Name);
            return new(null, Unavailable: true, new(ProviderName, Host, null, AiCall.Classify(ex), null, null, null));
        }
    }

    private void LogAzureError(HttpResponseMessage response, string body)
    {
        var code = "unknown";
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("code", out var value) && value.ValueKind == JsonValueKind.String)
            {
                code = value.GetString() switch
                {
                    "unsupported_parameter" => "unsupported_parameter",
                    "unsupported_value" => "unsupported_value",
                    "invalid_request_error" => "invalid_request_error",
                    "content_filter" => "content_filter",
                    "DeploymentNotFound" => "DeploymentNotFound",
                    "model_not_found" => "model_not_found",
                    "invalid_api_key" => "invalid_api_key",
                    "rate_limit_exceeded" => "rate_limit_exceeded",
                    _ => "unknown",
                };
            }
        }
        catch (JsonException) { }
        logger.LogWarning("Azure AI call failed with HTTP {Status}, error code {ErrorCode}.", (int)response.StatusCode, code);
    }

    public async Task<SuggestionResult> SuggestAsync(FactSet facts, CancellationToken ct = default)
    {
        var chat = await ChatJsonAsync(TermSuggesterPrompt.System, TermSuggesterPrompt.UserMessage(facts), ct);
        if (chat.Unavailable) return new(null, Unavailable: true, chat.Call);
        var (suggestion, unreadable) = TermSuggesterPrompt.Interpret(chat.Content);
        if (IsAzure)
        {
            if (unreadable) logger.LogWarning("Azure AI answered with text that is not the requested JSON.");
            return new(suggestion, Unavailable: unreadable,
                unreadable ? chat.Call with { ErrorCode = AiCall.Parse } : chat.Call);
        }
        if (unreadable) logger.LogWarning("AI call ({BaseUrl}) answered HTTP 200 with text that is not the requested JSON: {Preview}", BaseUrl, Preview(chat.Content));
        return new(Log(logger, "OpenAI-compatible", suggestion), Unavailable: unreadable,
            unreadable ? chat.Call with { ErrorCode = AiCall.Parse } : chat.Call);
    }

    internal static bool IsTransient(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException or JsonException
           or KeyNotFoundException or IndexOutOfRangeException or InvalidOperationException;

    internal static TermSuggestion? Log(ILogger logger, string provider, TermSuggestion? s)
    {
        logger.LogInformation("{Provider} term suggestion: {Terms} / {Headings}", provider,
            s is null ? "-" : string.Join(", ", s.Terms), s is null ? "-" : string.Join(", ", s.Headings));
        return s;
    }

    /// <summary>First 120 characters on one line, for the server log only (never sent to the client).</summary>
    internal static string Preview(string? content)
    {
        var t = Regex.Replace(content ?? "", @"\s+", " ").Trim();
        return t.Length > 120 ? t[..120] + "…" : t;
    }

    /// <summary>Kept for the existing test; delegates to the shared parser.</summary>
    public static TermSuggestion? Parse(string? content) => TermSuggesterPrompt.Parse(content);
}

using System.Security.Cryptography;
using System.Text;
using HsClassifier.Domain.Entities;
using HsClassifier.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HsClassifier.Infrastructure.Services;

/// <summary>Snapshot of effective AI provider settings (DB override -> IConfiguration -> built-in default).</summary>
public record AiRuntimeConfig(
    string Provider,
    string GroqBaseUrl,
    string GroqModel,
    string? GroqApiKey,
    string GeminiBaseUrl,
    string GeminiModel,
    string? GeminiApiKey,
    string AzureBaseUrl,
    string AzureModel,
    string? AzureApiKey,
    bool HasDbOverride);

/// <summary>Admin-safe view returned by the API; never exposes plaintext API keys.</summary>
public record AiConfigView(
    string Provider,
    string BaseUrl,
    string Model,
    bool HasApiKey,
    string? ApiKeyMasked,
    bool HasDbOverride);

public record UpdateAiConfigRequest(string Provider, string BaseUrl, string Model, string? ApiKey);

/// <summary>
/// Reads and updates runtime AI provider settings in <c>AppSettings</c> with AES-256-GCM encryption for API keys.
/// Changes take effect immediately without restarting the API.
/// </summary>
public class AiConfigService(IServiceScopeFactory scopes, IConfiguration config, TimeProvider? clock = null)
{
    public const string DefaultGroqBaseUrl = "https://api.groq.com/openai/v1";
    public const string DefaultGroqModel = "openai/gpt-oss-120b";
    public const string DefaultGeminiBaseUrl = "https://generativelanguage.googleapis.com";
    public const string DefaultGeminiModel = "gemini-flash-lite-latest";

    private const string KeyProvider = "ai.provider";
    private const string KeyGroqBaseUrl = "ai.groq.base_url";
    private const string KeyGroqModel = "ai.groq.model";
    private const string KeyGroqApiKey = "ai.groq.api_key_enc";
    private const string KeyGeminiBaseUrl = "ai.gemini.base_url";
    private const string KeyGeminiModel = "ai.gemini.model";
    private const string KeyGeminiApiKey = "ai.gemini.api_key_enc";
    private const string KeyAzureBaseUrl = "ai.azure.base_url";
    private const string KeyAzureModel = "ai.azure.model";
    private const string KeyAzureApiKey = "ai.azure.api_key_enc";

    private static readonly string[] AllKeys =
    [
        KeyProvider,
        KeyGroqBaseUrl, KeyGroqModel, KeyGroqApiKey,
        KeyGeminiBaseUrl, KeyGeminiModel, KeyGeminiApiKey,
        KeyAzureBaseUrl, KeyAzureModel, KeyAzureApiKey,
    ];

    private readonly object _lock = new();
    private volatile AiRuntimeConfig? _cached;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public AiRuntimeConfig GetCurrent()
    {
        var snap = _cached;
        if (snap is not null) return snap;

        lock (_lock)
        {
            if (_cached is not null) return _cached;
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<HsClassifierDbContext>();
            var rows = db.AppSettings.AsNoTracking()
                .Where(s => AllKeys.Contains(s.Key))
                .ToDictionary(s => s.Key, s => s.Value);
            _cached = BuildConfig(rows);
            return _cached;
        }
    }

    public AiConfigView GetView(string? forProvider = null)
    {
        var c = GetCurrent();
        var provider = NormalizeProvider(forProvider ?? c.Provider);
        if (provider == "gemini")
        {
            return new AiConfigView("gemini", c.GeminiBaseUrl, c.GeminiModel,
                !string.IsNullOrWhiteSpace(c.GeminiApiKey), MaskKey(c.GeminiApiKey), c.HasDbOverride);
        }
        if (provider == "azure")
        {
            return new AiConfigView("azure", c.AzureBaseUrl, c.AzureModel,
                !string.IsNullOrWhiteSpace(c.AzureApiKey), MaskKey(c.AzureApiKey), c.HasDbOverride);
        }
        return new AiConfigView("groq", c.GroqBaseUrl, c.GroqModel,
            !string.IsNullOrWhiteSpace(c.GroqApiKey), MaskKey(c.GroqApiKey), c.HasDbOverride);
    }

    public async Task<AiConfigView> SaveAsync(UpdateAiConfigRequest req, string? updatedBy, CancellationToken ct = default)
    {
        var provider = NormalizeProvider(req.Provider);
        var baseUrl = NormalizeBaseUrl(req.BaseUrl, provider);
        var model = req.Model?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(model) || model.Length > 200)
            throw new ArgumentException("Nama model wajib diisi (maks. 200 karakter).");

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HsClassifierDbContext>();
        var now = _clock.GetUtcNow().UtcDateTime;

        await UpsertAsync(db, KeyProvider, provider, updatedBy, now, ct);
        if (provider == "gemini")
        {
            await UpsertAsync(db, KeyGeminiBaseUrl, baseUrl, updatedBy, now, ct);
            await UpsertAsync(db, KeyGeminiModel, model, updatedBy, now, ct);
            if (!string.IsNullOrWhiteSpace(req.ApiKey))
                await UpsertAsync(db, KeyGeminiApiKey, Encrypt(req.ApiKey.Trim()), updatedBy, now, ct);
        }
        else if (provider == "azure")
        {
            await UpsertAsync(db, KeyAzureBaseUrl, baseUrl, updatedBy, now, ct);
            await UpsertAsync(db, KeyAzureModel, model, updatedBy, now, ct);
            if (!string.IsNullOrWhiteSpace(req.ApiKey))
                await UpsertAsync(db, KeyAzureApiKey, Encrypt(req.ApiKey.Trim()), updatedBy, now, ct);
        }
        else
        {
            await UpsertAsync(db, KeyGroqBaseUrl, baseUrl, updatedBy, now, ct);
            await UpsertAsync(db, KeyGroqModel, model, updatedBy, now, ct);
            if (!string.IsNullOrWhiteSpace(req.ApiKey))
                await UpsertAsync(db, KeyGroqApiKey, Encrypt(req.ApiKey.Trim()), updatedBy, now, ct);
        }

        await db.SaveChangesAsync(ct);
        Invalidate();
        return GetView(provider);
    }

    public async Task<AiConfigView> ResetAsync(CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HsClassifierDbContext>();
        var rows = await db.AppSettings.Where(s => AllKeys.Contains(s.Key)).ToListAsync(ct);
        if (rows.Count > 0)
        {
            db.AppSettings.RemoveRange(rows);
            await db.SaveChangesAsync(ct);
        }
        Invalidate();
        return GetView();
    }

    public void Invalidate()
    {
        lock (_lock) { _cached = null; }
    }

    private AiRuntimeConfig BuildConfig(IReadOnlyDictionary<string, string> rows)
    {
        string? Get(string k) => rows.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;

        var provider = NormalizeProvider(Get(KeyProvider) ?? config["Ai:Provider"]);
        var groqBase = (Get(KeyGroqBaseUrl) ?? config["Groq:BaseUrl"] ?? DefaultGroqBaseUrl).TrimEnd('/');
        var groqModel = Get(KeyGroqModel) ?? config["Groq:Model"] ?? DefaultGroqModel;
        var groqKey = Decrypt(Get(KeyGroqApiKey)) ?? config["Groq:ApiKey"];

        var geminiBase = (Get(KeyGeminiBaseUrl) ?? config["Gemini:BaseUrl"] ?? DefaultGeminiBaseUrl).TrimEnd('/');
        var geminiModel = Get(KeyGeminiModel) ?? config["Gemini:Model"] ?? DefaultGeminiModel;
        var geminiKey = Decrypt(Get(KeyGeminiApiKey)) ?? config["Gemini:ApiKey"];

        var azureBase = (Get(KeyAzureBaseUrl) ?? config["AzureOpenAi:BaseUrl"] ?? config["Azure:BaseUrl"] ?? "").TrimEnd('/');
        var azureModel = Get(KeyAzureModel) ?? config["AzureOpenAi:Model"] ?? config["Azure:Model"] ?? "";
        var azureKey = Decrypt(Get(KeyAzureApiKey)) ?? config["AzureOpenAi:ApiKey"] ?? config["Azure:ApiKey"];

        return new AiRuntimeConfig(provider, groqBase, groqModel, groqKey,
            geminiBase, geminiModel, geminiKey, azureBase, azureModel, azureKey, rows.Count > 0);
    }

    private static async Task UpsertAsync(HsClassifierDbContext db, string key, string value, string? updatedBy, DateTime now, CancellationToken ct)
    {
        var existing = await db.AppSettings.FindAsync([key], ct);
        if (existing is null)
            db.AppSettings.Add(new AppSetting { Key = key, Value = value, UpdatedAt = now, UpdatedBy = updatedBy });
        else
        {
            existing.Value = value;
            existing.UpdatedAt = now;
            existing.UpdatedBy = updatedBy;
        }
    }

    public static string NormalizeProvider(string? provider) =>
        provider?.Trim().ToLowerInvariant() switch
        {
            "gemini" => "gemini",
            "azure" => "azure",
            _ => "groq",
        };

    public static string NormalizeBaseUrl(string? url, string provider)
    {
        var trimmed = url?.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            if (provider == "azure")
                throw new ArgumentException("Base URL Azure OpenAI wajib diisi (contoh: https://<resource>.openai.azure.com/openai/v1).");
            return provider == "gemini" ? DefaultGeminiBaseUrl : DefaultGroqBaseUrl;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("Base URL harus berupa URL http:// atau https:// yang valid.");

        return trimmed;
    }

    public static string? MaskKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var trimmed = key.Trim();
        return trimmed.Length <= 8 ? "********" : $"••••••••{trimmed[^4..]}";
    }

    private byte[] DeriveEncryptionKey()
    {
        var secret = config["Jwt:Key"] ?? "hs-classifier-dev-key";
        return SHA256.HashData(Encoding.UTF8.GetBytes($"{secret}:ai-config-v1"));
    }

    public string Encrypt(string plaintext)
    {
        var key = DeriveEncryptionKey();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var cipherBytes = new byte[plainBytes.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plainBytes, cipherBytes, tag);
        return $"enc:v1:{Convert.ToBase64String(nonce)}:{Convert.ToBase64String(tag)}:{Convert.ToBase64String(cipherBytes)}";
    }

    public string? Decrypt(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;
        if (!stored.StartsWith("enc:v1:", StringComparison.Ordinal)) return stored;
        try
        {
            var parts = stored.Split(':');
            if (parts.Length != 5) return null;
            var nonce = Convert.FromBase64String(parts[2]);
            var tag = Convert.FromBase64String(parts[3]);
            var cipherBytes = Convert.FromBase64String(parts[4]);
            var plainBytes = new byte[cipherBytes.Length];
            using var aes = new AesGcm(DeriveEncryptionKey(), 16);
            aes.Decrypt(nonce, cipherBytes, tag, plainBytes);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch (CryptographicException) { return null; }
        catch (FormatException) { return null; }
    }
}

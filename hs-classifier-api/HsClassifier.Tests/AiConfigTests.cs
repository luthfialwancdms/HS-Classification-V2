using System.Reflection;
using System.Security.Claims;
using HsClassifier.API.Controllers;
using HsClassifier.Domain.Enums;
using HsClassifier.Infrastructure;
using HsClassifier.Infrastructure.Persistence;
using HsClassifier.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HsClassifier.Tests;

public class AiConfigTests
{
    private static ServiceProvider BuildSp(Dictionary<string, string?>? cfgValues = null)
    {
        var dict = new Dictionary<string, string?>
        {
            ["Jwt:Key"] = "unit-test-secret-key-with-at-least-32-bytes",
            ["Ai:Provider"] = "groq",
            ["Groq:BaseUrl"] = "https://api.groq.com/openai/v1",
            ["Groq:Model"] = "openai/gpt-oss-120b",
            ["Groq:ApiKey"] = "gsk_from_config_12345678",
        };
        if (cfgValues is not null)
            foreach (var (k, v) in cfgValues) dict[k] = v;

        var dbName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(dict).Build());
        services.AddDbContext<HsClassifierDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddInfrastructure();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [Fact]
    public void Encrypt_decrypt_roundtrip_and_masking()
    {
        using var sp = BuildSp();
        var svc = sp.GetRequiredService<AiConfigService>();

        var enc = svc.Encrypt("gsk_secret_abcd1234");
        Assert.StartsWith("enc:v1:", enc);
        Assert.DoesNotContain("gsk_secret_abcd1234", enc);
        Assert.Equal("gsk_secret_abcd1234", svc.Decrypt(enc));
        Assert.Equal("••••••••1234", AiConfigService.MaskKey("gsk_secret_abcd1234"));
        Assert.Equal("********", AiConfigService.MaskKey("short"));
        Assert.Null(AiConfigService.MaskKey(null));
    }

    [Fact]
    public async Task Save_encrypts_key_in_db_and_keeps_existing_key_when_blank()
    {
        using var sp = BuildSp();
        var svc = sp.GetRequiredService<AiConfigService>();

        var view1 = await svc.SaveAsync(new("groq", "https://proxy.example.com/v1/", "deepseek-v4.1-flash", "sk-new-9999"), "admin@x.com");
        Assert.Equal("https://proxy.example.com/v1", view1.BaseUrl);
        Assert.Equal("deepseek-v4.1-flash", view1.Model);
        Assert.True(view1.HasApiKey);
        Assert.Equal("••••••••9999", view1.ApiKeyMasked);
        Assert.True(view1.HasDbOverride);

        // Blank API key preserves the stored encrypted key
        var view2 = await svc.SaveAsync(new("groq", "https://proxy2.example.com/v1", "llama-3.3-70b", null), "admin@x.com");
        Assert.Equal("https://proxy2.example.com/v1", view2.BaseUrl);
        Assert.Equal("••••••••9999", view2.ApiKeyMasked);
        Assert.Equal("sk-new-9999", svc.GetCurrent().GroqApiKey);

        // Stored DB value is encrypted, never plaintext
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HsClassifierDbContext>();
        var row = await db.AppSettings.FindAsync("ai.groq.api_key_enc");
        Assert.NotNull(row);
        Assert.StartsWith("enc:v1:", row!.Value);
        Assert.DoesNotContain("sk-new-9999", row.Value);
    }

    [Fact]
    public async Task Switching_provider_at_runtime_changes_resolved_IAiProvider_and_reset_restores_config()
    {
        using var sp = BuildSp();
        var svc = sp.GetRequiredService<AiConfigService>();

        await svc.SaveAsync(new("azure", "https://myres.openai.azure.com/openai/v1", "gpt-5-mini", "az-key-4321"), "admin@x.com");
        using (var sAz = sp.CreateScope())
        {
            var p = sAz.ServiceProvider.GetRequiredService<IAiProvider>();
            Assert.Equal("azure-openai", p.ProviderName);
            Assert.Equal("gpt-5-mini", p.Model);
            Assert.True(p.IsConfigured);
        }

        await svc.SaveAsync(new("gemini", "https://generativelanguage.googleapis.com", "gemini-2.5-flash", "gem-key-7777"), "admin@x.com");
        using (var s1 = sp.CreateScope())
        {
            var p = s1.ServiceProvider.GetRequiredService<IAiProvider>();
            Assert.Equal("gemini", p.ProviderName);
            Assert.Equal("gemini-2.5-flash", p.Model);
            Assert.True(p.IsConfigured);
        }

        var reset = await svc.ResetAsync();
        Assert.False(reset.HasDbOverride);
        Assert.Equal("groq", reset.Provider);
        Assert.Equal("https://api.groq.com/openai/v1", reset.BaseUrl);
        Assert.Equal("••••••••5678", reset.ApiKeyMasked);

        using (var s2 = sp.CreateScope())
        {
            var p = s2.ServiceProvider.GetRequiredService<IAiProvider>();
            Assert.Equal("openai-compatible", p.ProviderName);
            Assert.Equal("openai/gpt-oss-120b", p.Model);
        }
    }

    [Fact]
    public async Task Controller_validates_url_and_requires_admin()
    {
        var auth = typeof(AdminAiConfigController).GetCustomAttribute<AuthorizeAttribute>()!;
        Assert.Equal(nameof(UserRole.Admin), auth.Roles);
        Assert.Null(typeof(AdminAiConfigController).GetCustomAttribute<AllowAnonymousAttribute>());

        using var sp = BuildSp();
        var controller = new AdminAiConfigController(
            sp.GetRequiredService<AiConfigService>(),
            sp.GetRequiredService<AiConnectionChecker>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Email, "admin@x.com")], "t")),
                },
            },
        };

        var bad = await controller.Save(new("groq", "ftp://not-http", "m", null), default);
        Assert.IsType<BadRequestObjectResult>(bad);
    }
}

using HsClassifier.Domain.Classification;
using HsClassifier.Domain.Entities;
using HsClassifier.Domain.Enums;
using HsClassifier.Infrastructure.Persistence;
using HsClassifier.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace HsClassifier.API.Controllers;

/// <summary>
/// Klasifikasi tanpa login. Hanya mengembalikan heading 4 digit (tanpa uraian, confidence, reasoning, atau tarif),
/// dibatasi <c>Quota:GuestDailyClassifications</c> (default 5) per hari per browser (header <c>X-Guest-Id</c>, UUID).
/// Kasus tamu disimpan atas nama pengguna sistem nonaktif <see cref="GuestEmail"/>, yang tidak bisa login.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/guest/classification")]
public class GuestClassificationController(
    ClassificationOrchestrator orchestrator, HsClassifierDbContext db, GuestQuotaService quota) : ControllerBase
{
    public const string GuestEmail = "guest@system.local";
    public const string GuestHeader = "X-Guest-Id";
    private const string NotDetermined = "Kode HS belum dapat ditentukan otomatis. Silakan login untuk analisis lengkap.";

    public record GuestResult(long? CaseId, string Status, string? Message, string? Heading,
        List<ClassificationQuestion>? Questions, List<string>? CandidateHeadings);

    private bool TryGuestId(out string id)
    {
        id = string.Empty;
        if (!Request.Headers.TryGetValue(GuestHeader, out var v) || !Guid.TryParse(v.ToString(), out var g)) return false;
        id = g.ToString("N");
        return true;
    }

    private async Task<int> GuestUserIdAsync()
    {
        async Task<int?> Find() => await db.AppUsers.Where(u => u.Email == GuestEmail).Select(u => (int?)u.Id).FirstOrDefaultAsync();
        if (await Find() is { } id) return id;
        try
        {
            // Inactive and with a random hash: nobody can sign in as this user.
            var user = new AppUser { Email = GuestEmail, Role = nameof(UserRole.Viewer), IsActive = false,
                PasswordHash = PasswordHashing.Hash(Guid.NewGuid().ToString("N")) };
            db.AppUsers.Add(user);
            await db.SaveChangesAsync();
            return user.Id;
        }
        catch (DbUpdateException) // another request created it first
        {
            db.ChangeTracker.Clear();
            return await Find() ?? throw new InvalidOperationException("Guest user could not be created.");
        }
    }

    /// <summary>Mulai klasifikasi sebagai tamu. Kuota habis: HTTP 429 <c>{ message, limit, used, resetAt }</c>.</summary>
    [EnableRateLimiting("classify")]
    [HttpPost("start")]
    public async Task<IActionResult> Start([FromBody] ClassificationStartRequest req)
    {
        if (!TryGuestId(out var guestId)) return BadRequest(new { message = $"Header {GuestHeader} tidak valid." });
        var q = quota.TryConsume(guestId);
        if (!q.Allowed)
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                message = $"Batas {q.Limit} analisis untuk tamu hari ini sudah habis. Silakan login untuk melanjutkan.",
                limit = q.Limit, used = q.Used, resetAt = q.ResetAt,
            });
        var r = await orchestrator.ClassifyAsync(await GuestUserIdAsync(), req.Facts ?? new());
        if (r.CaseId is { } id) quota.Own(id, guestId);
        return Ok(ToGuest(r));
    }

    /// <summary>Jawab pertanyaan klarifikasi. Tidak menambah hitungan kuota.</summary>
    [EnableRateLimiting("classify")]
    [HttpPost("{caseId:long}/facts")]
    public async Task<IActionResult> SubmitFacts(long caseId, [FromBody] ClassificationStartRequest req)
    {
        if (!TryGuestId(out var guestId)) return BadRequest(new { message = $"Header {GuestHeader} tidak valid." });
        var existing = quota.Owns(caseId, guestId) ? await db.ClassificationCases.FindAsync(caseId) : null;
        if (existing is null) return NotFound(new { message = "Case not found." });
        return Ok(ToGuest(await orchestrator.ClassifyAsync(await GuestUserIdAsync(), req.Facts ?? new(), existing)));
    }

    /// <summary>Sisa kuota tamu hari ini.</summary>
    [HttpGet("quota")]
    public IActionResult GetQuota()
    {
        if (!TryGuestId(out var guestId)) return BadRequest(new { message = $"Header {GuestHeader} tidak valid." });
        var q = quota.Get(guestId);
        return Ok(new { limit = q.Limit, used = q.Used, remaining = Math.Max(q.Limit - q.Used, 0), resetAt = q.ResetAt });
    }

    /// <summary>First 4 digits of a code ("8429.51.10" -> "8429"), or null when it has fewer than 4 digits.</summary>
    public static string? Heading(string? code)
    {
        var d = new string((code ?? string.Empty).Where(char.IsDigit).Take(4).ToArray());
        return d.Length == 4 ? d : null;
    }

    /// <summary>
    /// What a guest may see: a 4-digit heading, never a longer code. When every remaining candidate sits in one
    /// heading, the heading is the answer and no question is asked. Question impact lists (full codes) are removed.
    /// </summary>
    public static GuestResult ToGuest(ClassificationSessionResult r)
    {
        var headings = (r.CandidateCodes ?? []).Select(Heading).OfType<string>().Distinct().ToList();

        if (r.Status == "DETERMINED" && Heading(r.FinalCode) is { } h)
            return new(r.CaseId, "DETERMINED", null, h, null, null);

        if (r.Status == "NEED_CLARIFICATION")
        {
            if (headings.Count == 1) return new(r.CaseId, "DETERMINED", null, headings[0], null, null);
            var questions = (r.Questions ?? []).Select(q => new ClassificationQuestion
                { FactType = q.FactType, QuestionText = q.QuestionText, Options = q.Options, Choices = q.Choices }).ToList();
            return new(r.CaseId, r.Status, null, null, questions, headings);
        }

        return new(r.CaseId, r.Status == "ERROR" ? "ERROR" : "NEED_EXPERT_REVIEW", NotDetermined, null, null, null);
    }
}

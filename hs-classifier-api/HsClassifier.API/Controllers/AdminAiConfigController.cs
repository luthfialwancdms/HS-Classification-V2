using System.Security.Claims;
using HsClassifier.Domain.Enums;
using HsClassifier.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HsClassifier.API.Controllers;

/// <summary>
/// Admin runtime settings for AI provider, Base URL, model, and encrypted API key.
/// Never returns the plaintext API key.
/// </summary>
[ApiController]
[Authorize(Roles = nameof(UserRole.Admin))]
[Route("api/admin/ai/config")]
public class AdminAiConfigController(AiConfigService aiConfig, AiConnectionChecker checker) : ControllerBase
{
    [HttpGet]
    public IActionResult Get([FromQuery] string? provider = null) => Ok(aiConfig.GetView(provider));

    [HttpPut]
    public async Task<IActionResult> Save([FromBody] UpdateAiConfigRequest req, CancellationToken ct)
    {
        try
        {
            var actor = User.FindFirstValue(ClaimTypes.Email);
            var view = await aiConfig.SaveAsync(req, actor, ct);
            checker.Reset();
            return Ok(view);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("reset")]
    public async Task<IActionResult> Reset(CancellationToken ct)
    {
        var view = await aiConfig.ResetAsync(ct);
        checker.Reset();
        return Ok(view);
    }
}

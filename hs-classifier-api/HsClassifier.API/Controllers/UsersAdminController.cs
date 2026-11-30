using HsClassifier.Domain.Entities;
using HsClassifier.Domain.Enums;
using HsClassifier.Infrastructure.Persistence;
using HsClassifier.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HsClassifier.API.Controllers;

/// <summary>Admin CRUD for application users. Delete is a soft delete (IsActive=false) so case history keeps its owner.</summary>
[ApiController]
[Route("api/admin/users")]
[Authorize(Roles = nameof(UserRole.Admin))]
public class UsersAdminController(HsClassifierDbContext db) : ControllerBase
{
    private static readonly string Admin = nameof(UserRole.Admin);

    private int? CurrentUserId => int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null;

    private static UserDto ToDto(AppUser u) => new(u.Id, u.Email, u.Role, u.IsActive, u.CreatedAt);

    private IQueryable<AppUser> Visible => db.AppUsers.Where(u => u.Email != GuestClassificationController.GuestEmail);

    /// <summary>List users (guest system user hidden). Filters: search (email), role, isActive.</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? search, [FromQuery] string? role, [FromQuery] bool? isActive,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = Visible;
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(u => u.Email.Contains(search.Trim()));
        if (!string.IsNullOrWhiteSpace(role)) q = q.Where(u => u.Role == role);
        if (isActive is not null) q = q.Where(u => u.IsActive == isActive);

        var total = await q.CountAsync();
        var items = await q.OrderBy(u => u.Email).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        return Ok(new { total, page, pageSize, items = items.Select(ToDto) });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var u = await Visible.FirstOrDefaultAsync(x => x.Id == id);
        return u is null ? NotFound(new { message = "User tidak ditemukan." }) : Ok(ToDto(u));
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateUserRequest req)
    {
        var email = req.Email?.Trim();
        if (string.IsNullOrWhiteSpace(email) || email.Length > 200 || !email.Contains('@'))
            return BadRequest(new { message = "Email tidak valid." });
        if (string.IsNullOrWhiteSpace(req.Password) || req.Password.Length < 8)
            return BadRequest(new { message = "Password minimal 8 karakter." });
        var role = await ActiveRoleName(req.Role);
        if (role is null) return BadRequest(new { message = $"Role tidak valid atau nonaktif: {req.Role}" });
        if (await db.AppUsers.AnyAsync(u => u.Email == email))
            return Conflict(new { message = "Email sudah terdaftar." });

        var user = new AppUser { Email = email, PasswordHash = PasswordHashing.Hash(req.Password), Role = role, IsActive = true };
        db.AppUsers.Add(user);
        await db.SaveChangesAsync();
        return CreatedAtAction(nameof(Get), new { id = user.Id }, ToDto(user));
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateUserRequest req)
    {
        var user = await Visible.FirstOrDefaultAsync(x => x.Id == id);
        if (user is null) return NotFound(new { message = "User tidak ditemukan." });

        var newRole = user.Role;
        if (req.Role is not null)
        {
            var r = await ActiveRoleName(req.Role);
            if (r is null) return BadRequest(new { message = $"Role tidak valid atau nonaktif: {req.Role}" });
            newRole = r;
        }
        var newActive = req.IsActive ?? user.IsActive;

        var loseAdmin = user.Role == Admin && user.IsActive && (newRole != Admin || !newActive);
        if (loseAdmin)
        {
            if (CurrentUserId == user.Id)
                return BadRequest(new { message = "Anda tidak dapat menurunkan role atau menonaktifkan akun Anda sendiri." });
            if (!await OtherActiveAdmin(user.Id))
                return BadRequest(new { message = "Minimal harus ada satu Admin aktif." });
        }

        if (req.Email is not null)
        {
            var email = req.Email.Trim();
            if (string.IsNullOrWhiteSpace(email) || email.Length > 200 || !email.Contains('@'))
                return BadRequest(new { message = "Email tidak valid." });
            if (await db.AppUsers.AnyAsync(u => u.Email == email && u.Id != id))
                return Conflict(new { message = "Email sudah terdaftar." });
            user.Email = email;
        }
        user.Role = newRole;
        user.IsActive = newActive;
        await db.SaveChangesAsync();
        return Ok(ToDto(user));
    }

    [HttpPost("{id:int}/reset-password")]
    public async Task<IActionResult> ResetPassword(int id, [FromBody] ResetPasswordRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.NewPassword) || req.NewPassword.Length < 8)
            return BadRequest(new { message = "Password minimal 8 karakter." });
        var user = await Visible.FirstOrDefaultAsync(x => x.Id == id);
        if (user is null) return NotFound(new { message = "User tidak ditemukan." });
        user.PasswordHash = PasswordHashing.Hash(req.NewPassword);
        await db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>Soft delete: deactivates the user. Case history is kept.</summary>
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var user = await Visible.FirstOrDefaultAsync(x => x.Id == id);
        if (user is null) return NotFound(new { message = "User tidak ditemukan." });
        if (CurrentUserId == user.Id)
            return BadRequest(new { message = "Anda tidak dapat menghapus akun Anda sendiri." });
        if (user.Role == Admin && user.IsActive && !await OtherActiveAdmin(user.Id))
            return BadRequest(new { message = "Minimal harus ada satu Admin aktif." });
        user.IsActive = false;
        await db.SaveChangesAsync();
        return NoContent();
    }

    private Task<bool> OtherActiveAdmin(int exceptId) =>
        db.AppUsers.AnyAsync(u => u.Id != exceptId && u.Role == Admin && u.IsActive);

    private async Task<string?> ActiveRoleName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var names = await db.AppRoles.Where(r => r.IsActive).Select(r => r.Name).ToListAsync();
        return names.FirstOrDefault(n => string.Equals(n, name.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}

public record UserDto(int Id, string Email, string Role, bool IsActive, DateTime CreatedAt);
public record CreateUserRequest(string Email, string Password, string Role = "Classifier");
public record UpdateUserRequest(string? Email, string? Role, bool? IsActive);
public record ResetPasswordRequest(string NewPassword);

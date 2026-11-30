using System.Text.RegularExpressions;
using HsClassifier.Domain.Entities;
using HsClassifier.Domain.Enums;
using HsClassifier.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HsClassifier.API.Controllers;

/// <summary>
/// Admin CRUD for roles. System roles (Admin, Classifier, Viewer, ExpertReviewer) can be described but not renamed,
/// deactivated or deleted, because controllers authorize by those names. A custom role has no extra access
/// until code grants it (<c>[Authorize(Roles=...)]</c>).
/// </summary>
[ApiController]
[Route("api/admin/roles")]
[Authorize(Roles = nameof(UserRole.Admin))]
public partial class RolesAdminController(HsClassifierDbContext db) : ControllerBase
{
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]{1,49}$")]
    private static partial Regex NameFormat();

    private async Task<RoleDto> ToDto(AppRole r) =>
        new(r.Id, r.Name, r.Description, r.IsActive, r.IsSystem, await db.AppUsers.CountAsync(u => u.Role == r.Name));

    [HttpGet]
    public async Task<IActionResult> List()
    {
        var roles = await db.AppRoles.OrderByDescending(r => r.IsSystem).ThenBy(r => r.Name).ToListAsync();
        var counts = await db.AppUsers.GroupBy(u => u.Role).Select(g => new { g.Key, N = g.Count() }).ToListAsync();
        return Ok(roles.Select(r => new RoleDto(r.Id, r.Name, r.Description, r.IsActive, r.IsSystem,
            counts.FirstOrDefault(c => c.Key == r.Name)?.N ?? 0)));
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var r = await db.AppRoles.FindAsync(id);
        return r is null ? NotFound(new { message = "Role tidak ditemukan." }) : Ok(await ToDto(r));
    }

    /// <summary>Users that hold this role.</summary>
    [HttpGet("{id:int}/users")]
    public async Task<IActionResult> Users(int id)
    {
        var r = await db.AppRoles.FindAsync(id);
        if (r is null) return NotFound(new { message = "Role tidak ditemukan." });
        var users = await db.AppUsers
            .Where(u => u.Role == r.Name && u.Email != GuestClassificationController.GuestEmail)
            .OrderBy(u => u.Email).ToListAsync();
        return Ok(users.Select(u => new UserDto(u.Id, u.Email, u.Role, u.IsActive, u.CreatedAt)));
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] RoleRequest req)
    {
        var name = req.Name?.Trim() ?? "";
        if (!NameFormat().IsMatch(name))
            return BadRequest(new { message = "Nama role 2-50 karakter: huruf, angka, underscore; diawali huruf." });
        if (req.Description?.Length > 200) return BadRequest(new { message = "Deskripsi maksimal 200 karakter." });
        if ((await db.AppRoles.Select(r => r.Name).ToListAsync()).Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
            return Conflict(new { message = "Nama role sudah dipakai." });

        var role = new AppRole { Name = name, Description = req.Description?.Trim(), IsActive = req.IsActive ?? true };
        db.AppRoles.Add(role);
        await db.SaveChangesAsync();
        return CreatedAtAction(nameof(Get), new { id = role.Id }, await ToDto(role));
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] RoleRequest req)
    {
        var role = await db.AppRoles.FindAsync(id);
        if (role is null) return NotFound(new { message = "Role tidak ditemukan." });
        if (req.Description?.Length > 200) return BadRequest(new { message = "Deskripsi maksimal 200 karakter." });

        var name = req.Name?.Trim();
        var renaming = !string.IsNullOrEmpty(name) && name != role.Name;
        var deactivating = req.IsActive == false && role.IsActive;
        if (role.IsSystem && (renaming || deactivating))
            return BadRequest(new { message = "Role bawaan tidak dapat diganti namanya atau dinonaktifkan." });

        if (renaming)
        {
            if (!NameFormat().IsMatch(name!))
                return BadRequest(new { message = "Nama role 2-50 karakter: huruf, angka, underscore; diawali huruf." });
            if ((await db.AppRoles.Where(r => r.Id != id).Select(r => r.Name).ToListAsync())
                .Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                return Conflict(new { message = "Nama role sudah dipakai." });
            // Keep users attached to the role under its new name.
            foreach (var u in await db.AppUsers.Where(u => u.Role == role.Name).ToListAsync()) u.Role = name!;
            role.Name = name!;
        }
        if (req.Description is not null) role.Description = req.Description.Trim();
        if (req.IsActive is not null) role.IsActive = req.IsActive.Value;
        await db.SaveChangesAsync();
        return Ok(await ToDto(role));
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var role = await db.AppRoles.FindAsync(id);
        if (role is null) return NotFound(new { message = "Role tidak ditemukan." });
        if (role.IsSystem) return BadRequest(new { message = "Role bawaan tidak dapat dihapus." });
        var n = await db.AppUsers.CountAsync(u => u.Role == role.Name);
        if (n > 0) return Conflict(new { message = $"Role masih dipakai {n} user. Pindahkan user ke role lain dulu." });
        db.AppRoles.Remove(role);
        await db.SaveChangesAsync();
        return NoContent();
    }
}

public record RoleDto(int Id, string Name, string? Description, bool IsActive, bool IsSystem, int UserCount);
public record RoleRequest(string? Name, string? Description, bool? IsActive);

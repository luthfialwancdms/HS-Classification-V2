using System.Security.Claims;
using HsClassifier.API.Controllers;
using HsClassifier.Domain.Entities;
using HsClassifier.Domain.Enums;
using HsClassifier.Infrastructure.Persistence;
using HsClassifier.Infrastructure.Seeding;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace HsClassifier.Tests;

public class UserRoleAdminTests
{
    private static HsClassifierDbContext NewDb()
    {
        var db = new HsClassifierDbContext(new DbContextOptionsBuilder<HsClassifierDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        foreach (var n in new[] { "Admin", "Classifier", "Viewer", "ExpertReviewer" })
            db.AppRoles.Add(new AppRole { Name = n, IsSystem = true });
        db.SaveChanges();
        return db;
    }

    private static AppUser AddUser(HsClassifierDbContext db, string email, string role = "Classifier", bool active = true)
    {
        var u = new AppUser { Email = email, PasswordHash = "x", Role = role, IsActive = active };
        db.AppUsers.Add(u); db.SaveChanges();
        return u;
    }

    private static T As<T>(T c, int userId) where T : ControllerBase
    {
        c.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "t")),
        } };
        return c;
    }

    private static int Status(IActionResult r) => (r as IStatusCodeActionResult)?.StatusCode ?? 200;

    [Fact]
    public async Task Create_user_validates_and_rejects_duplicates_and_unknown_roles()
    {
        var db = NewDb(); var admin = AddUser(db, "a@x.com", "Admin");
        var c = As(new UsersAdminController(db), admin.Id);

        Assert.Equal(201, Status(await c.Create(new("new@x.com", "password1", "Viewer"))));
        Assert.Equal(409, Status(await c.Create(new("new@x.com", "password1", "Viewer"))));
        Assert.Equal(400, Status(await c.Create(new("b@x.com", "short", "Viewer"))));
        Assert.Equal(400, Status(await c.Create(new("b@x.com", "password1", "Nope"))));
        Assert.Equal(400, Status(await c.Create(new("not-an-email", "password1", "Viewer"))));
    }

    [Fact]
    public async Task List_hides_guest_and_filters()
    {
        var db = NewDb(); var admin = AddUser(db, "a@x.com", "Admin");
        AddUser(db, GuestClassificationController.GuestEmail, "Viewer", false);
        AddUser(db, "v@x.com", "Viewer");
        var c = As(new UsersAdminController(db), admin.Id);

        var all = (OkObjectResult)await c.List(null, null, null);
        Assert.Equal(2, (int)all.Value!.GetType().GetProperty("total")!.GetValue(all.Value)!);
        var viewers = (OkObjectResult)await c.List(null, "Viewer", null);
        Assert.Equal(1, (int)viewers.Value!.GetType().GetProperty("total")!.GetValue(viewers.Value)!);
    }

    [Fact]
    public async Task Cannot_remove_the_last_admin_or_yourself()
    {
        var db = NewDb(); var admin = AddUser(db, "a@x.com", "Admin"); var other = AddUser(db, "o@x.com", "Admin");
        var c = As(new UsersAdminController(db), admin.Id);

        Assert.Equal(400, Status(await c.Delete(admin.Id)));                       // self
        Assert.Equal(400, Status(await c.Update(admin.Id, new(null, "Viewer", null)))); // self demote
        Assert.Equal(204, Status(await c.Delete(other.Id)));                       // another admin: ok, one remains

        var onlyAdmin = As(new UsersAdminController(db), 999);                     // someone else tries to remove the last one
        Assert.Equal(400, Status(await onlyAdmin.Delete(admin.Id)));
        Assert.Equal(400, Status(await onlyAdmin.Update(admin.Id, new(null, null, false))));
    }

    [Fact]
    public async Task Delete_is_soft_and_guest_is_untouchable()
    {
        var db = NewDb(); var admin = AddUser(db, "a@x.com", "Admin"); var u = AddUser(db, "u@x.com");
        var guest = AddUser(db, GuestClassificationController.GuestEmail, "Viewer", false);
        var c = As(new UsersAdminController(db), admin.Id);

        Assert.Equal(204, Status(await c.Delete(u.Id)));
        Assert.False((await db.AppUsers.FindAsync(u.Id))!.IsActive);
        Assert.Equal(404, Status(await c.Delete(guest.Id)));
        Assert.Equal(404, Status(await c.Get(guest.Id)));
    }

    [Fact]
    public async Task Update_changes_email_role_and_blocks_duplicate_email()
    {
        var db = NewDb(); var admin = AddUser(db, "a@x.com", "Admin"); var u = AddUser(db, "u@x.com");
        var c = As(new UsersAdminController(db), admin.Id);

        Assert.Equal(200, Status(await c.Update(u.Id, new("u2@x.com", "ExpertReviewer", null))));
        Assert.Equal("ExpertReviewer", (await db.AppUsers.FindAsync(u.Id))!.Role);
        Assert.Equal(409, Status(await c.Update(u.Id, new("a@x.com", null, null))));
    }

    [Fact]
    public async Task Reset_password_changes_hash()
    {
        var db = NewDb(); var admin = AddUser(db, "a@x.com", "Admin"); var u = AddUser(db, "u@x.com");
        var c = As(new UsersAdminController(db), admin.Id);

        Assert.Equal(400, Status(await c.ResetPassword(u.Id, new("short"))));
        Assert.Equal(204, Status(await c.ResetPassword(u.Id, new("newpassword1"))));
        Assert.NotEqual("x", (await db.AppUsers.FindAsync(u.Id))!.PasswordHash);
    }

    [Fact]
    public async Task Custom_role_lifecycle_and_system_role_protection()
    {
        var db = NewDb(); var admin = AddUser(db, "a@x.com", "Admin");
        var rc = As(new RolesAdminController(db), admin.Id);
        var uc = As(new UsersAdminController(db), admin.Id);

        Assert.Equal(400, Status(await rc.Create(new("1bad name", null, null))));
        Assert.Equal(409, Status(await rc.Create(new("viewer", null, null))));      // case-insensitive duplicate
        Assert.Equal(201, Status(await rc.Create(new("Auditor", "Audit", null))));

        Assert.Equal(201, Status(await uc.Create(new("au@x.com", "password1", "auditor"))));
        var role = await db.AppRoles.SingleAsync(r => r.Name == "Auditor");
        Assert.Equal("Auditor", (await db.AppUsers.SingleAsync(u => u.Email == "au@x.com")).Role); // canonical casing

        Assert.Equal(409, Status(await rc.Delete(role.Id)));                        // still in use

        Assert.Equal(200, Status(await rc.Update(role.Id, new("Auditors", null, null))));  // rename moves users
        Assert.Equal("Auditors", (await db.AppUsers.SingleAsync(u => u.Email == "au@x.com")).Role);

        var user = await db.AppUsers.SingleAsync(u => u.Email == "au@x.com");
        Assert.Equal(200, Status(await uc.Update(user.Id, new(null, "Viewer", null))));
        Assert.Equal(204, Status(await rc.Delete(role.Id)));

        var sys = await db.AppRoles.SingleAsync(r => r.Name == "Admin");
        Assert.Equal(400, Status(await rc.Update(sys.Id, new("Boss", null, null))));
        Assert.Equal(400, Status(await rc.Update(sys.Id, new(null, null, false))));
        Assert.Equal(400, Status(await rc.Delete(sys.Id)));
        Assert.Equal(200, Status(await rc.Update(sys.Id, new(null, "Akses penuh", null)))); // description is editable
    }

    [Fact]
    public async Task Inactive_role_cannot_be_assigned()
    {
        var db = NewDb(); var admin = AddUser(db, "a@x.com", "Admin");
        db.AppRoles.Add(new AppRole { Name = "Old", IsActive = false }); db.SaveChanges();
        var uc = As(new UsersAdminController(db), admin.Id);
        Assert.Equal(400, Status(await uc.Create(new("o@x.com", "password1", "Old"))));
    }

    [Fact]
    public void Controllers_are_admin_only()
    {
        foreach (var t in new[] { typeof(UsersAdminController), typeof(RolesAdminController) })
        {
            var attr = (Microsoft.AspNetCore.Authorization.AuthorizeAttribute)Attribute.GetCustomAttribute(
                t, typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute))!;
            Assert.Equal(nameof(UserRole.Admin), attr.Roles);
        }
    }
}

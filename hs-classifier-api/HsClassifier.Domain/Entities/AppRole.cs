namespace HsClassifier.Domain.Entities;

/// <summary>
/// A role an admin can assign to users. The four built-in roles (<see cref="Enums.UserRole"/>) are system roles:
/// they cannot be renamed or deleted because controllers authorize by those names.
/// A custom role only carries access that the code grants to its name.
/// </summary>
public class AppRole
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsSystem { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

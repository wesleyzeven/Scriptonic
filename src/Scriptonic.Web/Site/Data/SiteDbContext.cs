using Microsoft.EntityFrameworkCore;

namespace Scriptonic.Web.Site.Data;

public class SiteDbContext : DbContext
{
    public SiteDbContext(DbContextOptions<SiteDbContext> options) : base(options)
    {
    }

    public DbSet<ContactMessage> ContactMessages => Set<ContactMessage>();

    public DbSet<LoginCode> LoginCodes => Set<LoginCode>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ContactMessage>(entity =>
        {
            entity.HasKey(m => m.Id);
            entity.Property(m => m.Name).HasMaxLength(200).IsRequired();
            entity.Property(m => m.Email).HasMaxLength(320).IsRequired();
            entity.Property(m => m.Company).HasMaxLength(200);
            entity.Property(m => m.Subject).HasMaxLength(100).IsRequired();
            entity.Property(m => m.Message).HasMaxLength(4000).IsRequired();
            entity.HasIndex(m => m.CreatedUtc);
        });

        modelBuilder.Entity<LoginCode>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Email).HasMaxLength(320).IsRequired();
            entity.Property(c => c.CodeHash).HasMaxLength(64);
            entity.Property(c => c.Salt).HasMaxLength(32);
            entity.Property(c => c.RequestIp).HasMaxLength(64);
            entity.HasIndex(c => new { c.Email, c.CreatedUtc });
            entity.HasIndex(c => new { c.RequestIp, c.CreatedUtc });
            entity.HasIndex(c => c.CreatedUtc);
        });
    }
}

public class ContactMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime CreatedUtc { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? Company { get; set; }
    public string Subject { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public bool Handled { get; set; }
}

/// <summary>
/// One request for a portal login code (see <c>PortalLoginService</c>). Rows
/// are also written for addresses that may not log in (without a code), so
/// throttling behaves the same for known and unknown addresses. Purged after
/// a day.
/// </summary>
public class LoginCode
{
    public int Id { get; set; }

    /// <summary>Normalized (trimmed, lower-case) e-mail address.</summary>
    public string Email { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; }

    public DateTime ExpiresUtc { get; set; }

    /// <summary>HMAC-SHA256 of the code keyed with <see cref="Salt"/>; null when no code was issued.</summary>
    public string? CodeHash { get; set; }

    public string? Salt { get; set; }

    /// <summary>Guesses so far, the correct one included.</summary>
    public int Attempts { get; set; }

    /// <summary>Set once the code is used, superseded by a newer code or burned by too many guesses.</summary>
    public DateTime? UsedUtc { get; set; }

    /// <summary>Set when the code was entered correctly (the last counted attempt was the right one).</summary>
    public DateTime? VerifiedUtc { get; set; }

    /// <summary>e-Boekhouden relation found for an address without a member yet; used to create the member.</summary>
    public long? RelationId { get; set; }

    public string? RequestIp { get; set; }
}

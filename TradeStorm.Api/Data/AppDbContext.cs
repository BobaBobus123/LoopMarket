using Microsoft.EntityFrameworkCore;
using TradeStorm.Api.Models;

namespace TradeStorm.Api.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<User> Users { get; set; }
    public DbSet<Category> Categories { get; set; }
    public DbSet<Listing> Listings { get; set; }
    public DbSet<Message> Messages { get; set; }
    public DbSet<Notification> Notifications { get; set; }
    public DbSet<Review> Reviews { get; set; }
    public DbSet<Favorite> Favorites { get; set; }
    public DbSet<Order> Orders { get; set; }
    public DbSet<Complaint> Complaints { get; set; }
    public DbSet<AdminAuditLog> AdminAuditLogs { get; set; }
    public DbSet<SiteAnnouncement> SiteAnnouncements { get; set; }
    public DbSet<StoredFile> StoredFiles { get; set; }
    public DbSet<Brand> Brands { get; set; }
    public DbSet<PasswordResetSession> PasswordResetSessions { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Налаштування зв'язків брендів
        modelBuilder.Entity<Brand>()
            .HasIndex(b => b.Slug)
            .IsUnique();

        modelBuilder.Entity<Brand>()
            .HasOne(b => b.Seller)
            .WithMany()
            .HasForeignKey(b => b.SellerId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Listing>()
            .HasOne(l => l.Brand)
            .WithMany(b => b.Listings)
            .HasForeignKey(l => l.BrandId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Listing>()
            .HasIndex(l => l.BrandId);


        // Унікальний індекс для обраного: користувач не може двічі додати один товар в обране
        modelBuilder.Entity<Favorite>()
            .HasIndex(f => new { f.UserId, f.ListingId })
            .IsUnique();

        // Індекси для прискорення фільтрації та пошуку (Етап 2 та 4)
        modelBuilder.Entity<Category>()
            .HasIndex(c => c.ParentId);

        modelBuilder.Entity<Category>()
            .HasOne(c => c.Parent)
            .WithMany(c => c.Subcategories)
            .HasForeignKey(c => c.ParentId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Listing>()
            .HasIndex(l => l.CategoryId);

        modelBuilder.Entity<Listing>()
            .HasIndex(l => l.Price);

        modelBuilder.Entity<Listing>()
            .HasIndex(l => l.CreatedAt);

        modelBuilder.Entity<Listing>()
            .HasIndex(l => l.Status);

        // Автор оголошення (SellerId) є абсолютно незмінним: автор назавжди закріплюється за тим, хто його створив
        modelBuilder.Entity<Listing>()
            .Property(l => l.SellerId)
            .Metadata.SetAfterSaveBehavior(Microsoft.EntityFrameworkCore.Metadata.PropertySaveBehavior.Ignore);

        // Налаштування зв'язків замовлень
        modelBuilder.Entity<Order>()
            .HasOne(o => o.Buyer)
            .WithMany()
            .HasForeignKey(o => o.BuyerId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Order>()
            .HasOne(o => o.Seller)
            .WithMany()
            .HasForeignKey(o => o.SellerId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Order>()
            .HasOne(o => o.Listing)
            .WithMany()
            .HasForeignKey(o => o.ListingId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Order>()
            .HasIndex(o => o.BuyerId);

        modelBuilder.Entity<Order>()
            .HasIndex(o => o.SellerId);

        modelBuilder.Entity<Order>()
            .HasIndex(o => o.Status);

        // Налаштування зв'язків скарг модерації
        modelBuilder.Entity<Complaint>()
            .HasOne(c => c.Reporter)
            .WithMany()
            .HasForeignKey(c => c.ReporterId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Complaint>()
            .HasOne(c => c.TargetUser)
            .WithMany()
            .HasForeignKey(c => c.TargetUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Complaint>()
            .HasOne(c => c.Listing)
            .WithMany()
            .HasForeignKey(c => c.ListingId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Complaint>()
            .HasIndex(c => c.Status);

        // Додаткові індекси для високого навантаження (автентифікація, Telegram-бот, сповіщення, файли)
        modelBuilder.Entity<User>()
            .HasIndex(u => u.Email);

        modelBuilder.Entity<User>()
            .HasIndex(u => u.PhoneNumber);

        modelBuilder.Entity<User>()
            .HasIndex(u => u.TelegramChatId);

        modelBuilder.Entity<Listing>()
            .HasIndex(l => new { l.SellerId, l.Status });

        modelBuilder.Entity<StoredFile>()
            .HasIndex(f => f.FileName);

        modelBuilder.Entity<Notification>()
            .HasIndex(n => new { n.UserId, n.IsRead, n.CreatedAt });

        modelBuilder.Entity<Review>()
            .HasIndex(r => r.TargetUserId);

        modelBuilder.Entity<PasswordResetSession>()
            .HasIndex(p => p.SessionToken)
            .IsUnique();

        modelBuilder.Entity<PasswordResetSession>()
            .HasIndex(p => new { p.UserId, p.CreatedAt });
    }
}

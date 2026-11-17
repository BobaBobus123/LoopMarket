using System;
using System.IO;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using TradeStorm.Api.Models;

namespace TradeStorm.Api.Data;

public static class SqliteToPostgresMigrator
{
    private static DateTime ToUtc(DateTime dt) =>
        dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt, DateTimeKind.Utc);

    private static DateTime? ToUtc(DateTime? dt) =>
        !dt.HasValue ? null : (dt.Value.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt.Value, DateTimeKind.Utc));

    public static void MigrateIfTargetEmpty(AppDbContext targetPgDb, string contentRootPath)
    {
        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

        // Шукаємо файл loopmarket.db
        var candidatePaths = new[]
        {
            Path.Combine(contentRootPath, "loopmarket.db"),
            Path.Combine(contentRootPath, "..", "loopmarket.db"),
            @"D:\LoopMarket\TradeStorm.Api\loopmarket.db",
            "loopmarket.db"
        };

        var sqlitePath = candidatePaths.FirstOrDefault(File.Exists);
        if (string.IsNullOrEmpty(sqlitePath))
        {
            throw new FileNotFoundException($"[PostgreSQL Migrator] Файл SQLite loopmarket.db не знайдено. Шукали у: {string.Join(", ", candidatePaths)}");
        }

        Console.WriteLine($"[PostgreSQL Migrator] Перевірка та міграція даних із {sqlitePath} у PostgreSQL...");

        var sqliteOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={sqlitePath}")
            .Options;

        using var srcDb = new AppDbContext(sqliteOptions);

        // Безпечне оновлення NULL значень у старих записах SQLite для сумісності з EF Core
        string[] sqliteFixes =
        {
            "ALTER TABLE Categories ADD COLUMN Icon TEXT;",
            "ALTER TABLE Categories ADD COLUMN ParentId INTEGER;",
            "ALTER TABLE Listings ADD COLUMN VideoUrl TEXT;",
            "ALTER TABLE Listings ADD COLUMN BrandId INTEGER;",
            "ALTER TABLE Users ADD COLUMN IsEmailVerified INTEGER DEFAULT 0;",
            "ALTER TABLE Users ADD COLUMN EmailVerificationCode TEXT;",
            "ALTER TABLE Users ADD COLUMN EmailVerificationCodeExpiresAt TEXT;",
            "ALTER TABLE Users ADD COLUMN IsPremium INTEGER DEFAULT 0;",
            "ALTER TABLE Users ADD COLUMN PremiumUntil TEXT;",
            "ALTER TABLE Users ADD COLUMN PremiumPlan TEXT;",
            "ALTER TABLE Orders ADD COLUMN OrderCode TEXT;",
            "UPDATE SiteAnnouncements SET Title = '' WHERE Title IS NULL;",
            "UPDATE SiteAnnouncements SET TargetPage = 'all' WHERE TargetPage IS NULL;",
            "UPDATE SiteAnnouncements SET Placement = 'top' WHERE Placement IS NULL;",
            "UPDATE AdminAuditLogs SET AdminEmail = '' WHERE AdminEmail IS NULL;",
            "UPDATE AdminAuditLogs SET Action = '' WHERE Action IS NULL;"
        };

        foreach (var sql in sqliteFixes)
        {
            try { srcDb.Database.ExecuteSqlRaw(sql); } catch { }
        }

        // 1. Категорії
        if (!targetPgDb.Categories.Any())
        {
            var categories = srcDb.Categories.AsNoTracking().ToList();
            if (categories.Any())
            {
                targetPgDb.Categories.AddRange(categories);
                targetPgDb.SaveChanges();
                ResetSequence(targetPgDb, "Categories");
                Console.WriteLine($"[PostgreSQL Migrator] Перенесено {categories.Count} категорій.");
            }
        }

        // 2. Бренди (якщо є)
        try
        {
            if (!targetPgDb.Brands.Any())
            {
                var brands = srcDb.Brands.AsNoTracking().ToList();
                if (brands.Any())
                {
                    foreach (var b in brands) b.CreatedAt = ToUtc(b.CreatedAt);
                    targetPgDb.Brands.AddRange(brands);
                    targetPgDb.SaveChanges();
                    ResetSequence(targetPgDb, "Brands");
                    Console.WriteLine($"[PostgreSQL Migrator] Перенесено {brands.Count} брендів.");
                }
            }
        }
        catch { }

        // 3. Користувачі
        if (!targetPgDb.Users.Any())
        {
            var users = srcDb.Users.AsNoTracking().ToList();
            if (users.Any())
            {
                foreach (var u in users)
                {
                    u.RefreshTokenExpiryTime = ToUtc(u.RefreshTokenExpiryTime);
                    u.MutedUntil = ToUtc(u.MutedUntil);
                    u.PremiumUntil = ToUtc(u.PremiumUntil);
                }
                targetPgDb.Users.AddRange(users);
                targetPgDb.SaveChanges();
                ResetSequence(targetPgDb, "Users");
                Console.WriteLine($"[PostgreSQL Migrator] Перенесено {users.Count} користувачів.");
            }
        }

        // 4. Оголошення (Товари)
        if (!targetPgDb.Listings.Any())
        {
            var listings = srcDb.Listings.AsNoTracking().ToList();
            if (listings.Any())
            {
                foreach (var l in listings)
                {
                    l.CreatedAt = ToUtc(l.CreatedAt);
                }
                targetPgDb.Listings.AddRange(listings);
                targetPgDb.SaveChanges();
                ResetSequence(targetPgDb, "Listings");
                Console.WriteLine($"[PostgreSQL Migrator] Перенесено {listings.Count} товарів.");
            }
        }

        // 5. Замовлення
        if (!targetPgDb.Orders.Any())
        {
            var orders = srcDb.Orders.AsNoTracking().ToList();
            if (orders.Any())
            {
                foreach (var o in orders)
                {
                    o.CreatedAt = ToUtc(o.CreatedAt);
                }
                targetPgDb.Orders.AddRange(orders);
                targetPgDb.SaveChanges();
                ResetSequence(targetPgDb, "Orders");
                Console.WriteLine($"[PostgreSQL Migrator] Перенесено {orders.Count} замовлень.");
            }
        }

        // 6. Повідомлення (Чати)
        if (!targetPgDb.Messages.Any())
        {
            var messages = srcDb.Messages.AsNoTracking().ToList();
            if (messages.Any())
            {
                foreach (var m in messages)
                {
                    m.SentAt = ToUtc(m.SentAt);
                }
                targetPgDb.Messages.AddRange(messages);
                targetPgDb.SaveChanges();
                ResetSequence(targetPgDb, "Messages");
                Console.WriteLine($"[PostgreSQL Migrator] Перенесено {messages.Count} повідомлень чатів.");
            }
        }

        // 7. Сповіщення
        if (!targetPgDb.Notifications.Any())
        {
            var notifications = srcDb.Notifications.AsNoTracking().ToList();
            if (notifications.Any())
            {
                foreach (var n in notifications)
                {
                    n.CreatedAt = ToUtc(n.CreatedAt);
                }
                targetPgDb.Notifications.AddRange(notifications);
                targetPgDb.SaveChanges();
                ResetSequence(targetPgDb, "Notifications");
                Console.WriteLine($"[PostgreSQL Migrator] Перенесено {notifications.Count} сповіщень.");
            }
        }

        // 8. Відгуки
        if (!targetPgDb.Reviews.Any())
        {
            var reviews = srcDb.Reviews.AsNoTracking().ToList();
            if (reviews.Any())
            {
                foreach (var r in reviews)
                {
                    r.CreatedAt = ToUtc(r.CreatedAt);
                }
                targetPgDb.Reviews.AddRange(reviews);
                targetPgDb.SaveChanges();
                ResetSequence(targetPgDb, "Reviews");
                Console.WriteLine($"[PostgreSQL Migrator] Перенесено {reviews.Count} відгуків.");
            }
        }

        // 9. Обране (Favorites)
        if (!targetPgDb.Favorites.Any())
        {
            var favorites = srcDb.Favorites.AsNoTracking().ToList();
            if (favorites.Any())
            {
                foreach (var f in favorites)
                {
                    f.CreatedAt = ToUtc(f.CreatedAt);
                }
                targetPgDb.Favorites.AddRange(favorites);
                targetPgDb.SaveChanges();
                ResetSequence(targetPgDb, "Favorites");
                Console.WriteLine($"[PostgreSQL Migrator] Перенесено {favorites.Count} записів обраного.");
            }
        }

        // 10. Скарги (Complaints)
        if (!targetPgDb.Complaints.Any())
        {
            var complaints = srcDb.Complaints.AsNoTracking().ToList();
            if (complaints.Any())
            {
                foreach (var c in complaints)
                {
                    c.CreatedAt = ToUtc(c.CreatedAt);
                }
                targetPgDb.Complaints.AddRange(complaints);
                targetPgDb.SaveChanges();
                ResetSequence(targetPgDb, "Complaints");
                Console.WriteLine($"[PostgreSQL Migrator] Перенесено {complaints.Count} скарг.");
            }
        }

        // 11. Оголошення сайту (SiteAnnouncements)
        if (!targetPgDb.SiteAnnouncements.Any())
        {
            var announcements = srcDb.SiteAnnouncements.AsNoTracking().ToList();
            if (announcements.Any())
            {
                foreach (var a in announcements)
                {
                    a.CreatedAt = ToUtc(a.CreatedAt);
                    a.ExpiresAt = ToUtc(a.ExpiresAt);
                }
                targetPgDb.SiteAnnouncements.AddRange(announcements);
                targetPgDb.SaveChanges();
                ResetSequence(targetPgDb, "SiteAnnouncements");
                Console.WriteLine($"[PostgreSQL Migrator] Перенесено {announcements.Count} системних оголошень.");
            }
        }

        // 12. Аудит адміна (AdminAuditLogs)
        if (!targetPgDb.AdminAuditLogs.Any())
        {
            var auditLogs = srcDb.AdminAuditLogs.AsNoTracking().ToList();
            if (auditLogs.Any())
            {
                foreach (var a in auditLogs)
                {
                    a.CreatedAt = ToUtc(a.CreatedAt);
                }
                targetPgDb.AdminAuditLogs.AddRange(auditLogs);
                targetPgDb.SaveChanges();
                ResetSequence(targetPgDb, "AdminAuditLogs");
                Console.WriteLine($"[PostgreSQL Migrator] Перенесено {auditLogs.Count} записів аудиту дій адміна.");
            }
        }

        Console.WriteLine("[PostgreSQL Migrator] УСПІХ! Усі дані успішно перенесено з SQLite у PostgreSQL.");
    }

    private static void ResetSequence(AppDbContext db, string tableName)
    {
        try
        {
            var sql = $@"SELECT setval(pg_get_serial_sequence('""{tableName}""', 'Id'), COALESCE((SELECT MAX(""Id"") FROM ""{tableName}""), 1));";
            db.Database.ExecuteSqlRaw(sql);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PostgreSQL Migrator] Помилка скидання послідовності для {tableName}: {ex.Message}");
        }
    }
}

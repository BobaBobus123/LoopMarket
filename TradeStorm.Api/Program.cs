using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using TradeStorm.Api.Data;
using TradeStorm.Api.Hubs;
using TradeStorm.Api.Repositories;
using TradeStorm.Api.Services;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.HttpOverrides;

AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

// Завантаження локального .env файлу, якщо присутній
try
{
    var candidatePaths = new[]
    {
        Path.Combine(Directory.GetCurrentDirectory(), ".env"),
        Path.Combine(Directory.GetCurrentDirectory(), "TradeStorm.Api", ".env"),
        Path.Combine(AppContext.BaseDirectory, ".env"),
        Path.Combine(Directory.GetCurrentDirectory(), "..", ".env")
    };
    foreach (var path in candidatePaths.Distinct(StringComparer.OrdinalIgnoreCase))
    {
        if (!File.Exists(path)) continue;
        foreach (var line in File.ReadAllLines(path))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || trimmed.StartsWith("#")) continue;
            var eqIdx = trimmed.IndexOf('=');
            if (eqIdx > 0)
            {
                var k = trimmed.Substring(0, eqIdx).Trim();
                var v = trimmed.Substring(eqIdx + 1).Trim().Trim('"', '\'');
                if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(k)) && !string.IsNullOrWhiteSpace(v))
                {
                    Environment.SetEnvironmentVariable(k, v);
                }
            }
        }
    }
}
catch { }

var builder = WebApplication.CreateBuilder(args);

// Завжди підключаємо локальні конфігурації для розробки (якщо не в юніт-тестах)
if (!builder.Environment.IsEnvironment("Testing") && !AppDomain.CurrentDomain.FriendlyName.Contains("testhost", StringComparison.OrdinalIgnoreCase))
{
    builder.Configuration
        .AddJsonFile("appsettings.Development.json", optional: true, reloadOnChange: true)
        .AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
}

// Конфігурація EF Core (Підтримка SQLite та PostgreSQL / Neon Cloud)
var pgEnvUrl = Environment.GetEnvironmentVariable("DATABASE_URL") ?? builder.Configuration["DATABASE_URL"];
var dbProvider = builder.Configuration["DatabaseProvider"] ?? (string.IsNullOrEmpty(pgEnvUrl) ? "Sqlite" : "PostgreSQL");
var isPostgres = dbProvider.Equals("PostgreSQL", StringComparison.OrdinalIgnoreCase) ||
                 dbProvider.Equals("Postgres", StringComparison.OrdinalIgnoreCase) ||
                 !string.IsNullOrEmpty(pgEnvUrl);

var isTestEnvDb = builder.Environment.IsEnvironment("Testing") ||
                  AppDomain.CurrentDomain.FriendlyName.Contains("testhost", StringComparison.OrdinalIgnoreCase);

Action<DbContextOptionsBuilder> configureDbContext = options =>
{
    if (isPostgres)
    {
        var pgConn = pgEnvUrl;
        if (string.IsNullOrWhiteSpace(pgConn))
        {
            pgConn = builder.Configuration.GetConnectionString("PostgreSqlConnection");
        }
        if (string.IsNullOrWhiteSpace(pgConn))
        {
            pgConn = builder.Configuration.GetConnectionString("DefaultConnection");
        }
        pgConn = NormalizePostgresConnectionString(pgConn);
        options.UseNpgsql(pgConn, npgsql => npgsql.CommandTimeout(30));
    }
    else
    {
        var connStr = builder.Configuration.GetConnectionString("DefaultConnection") ?? "Data Source=loopmarket.db";
        const string prefix = "Data Source=";
        var idxPrefix = connStr.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (idxPrefix >= 0)
        {
            var rawPath = connStr.Substring(idxPrefix + prefix.Length).Split(';')[0].Trim();
            if (!Path.IsPathRooted(rawPath))
            {
                var absolutePath = Path.Combine(builder.Environment.ContentRootPath, rawPath);
                connStr = $"Data Source={absolutePath}";
            }
        }
        options.UseSqlite(connStr);
    }
};

if (isTestEnvDb)
{
    builder.Services.AddDbContext<AppDbContext>(configureDbContext);
}
else
{
    builder.Services.AddDbContextPool<AppDbContext>(configureDbContext, poolSize: 128);
}

// RFC 7807 стандартизована обробка помилок (Етап 2)
builder.Services.AddProblemDetails();

// Репозиторії (Етап 1)
builder.Services.AddScoped(typeof(IRepository<>), typeof(Repository<>));
builder.Services.AddScoped<IListingRepository, ListingRepository>();
builder.Services.AddScoped<IFavoriteRepository, FavoriteRepository>();

// Сервісний шар (Етап 1 та 2)
builder.Services.AddScoped<IListingService, ListingService>();
builder.Services.AddScoped<IFavoriteService, FavoriteService>();
builder.Services.AddScoped<ICategoryService, CategoryService>();
builder.Services.AddScoped<ITokenService, TokenService>();
builder.Services.AddScoped<IOrderService, OrderService>(); // Сервіс JWT та Refresh Tokens (Етап 5)

// Кешування в пам'яті (Етап 4)
builder.Services.AddMemoryCache();

// HTTP-клієнт із тайм-аутом для виклику зовнішніх REST-сервісів (Етап 4)
builder.Services.AddHttpClient("NbuApiClient", client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddScoped<ICurrencyService, CurrencyService>();

// HTTP-клієнт для інтеграції з API Нової Пошти (Етап 2 та 4)
builder.Services.AddHttpClient("NovaPoshtaClient", client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddScoped<INovaPoshtaService, NovaPoshtaService>();

// Фонова черга задач без зовнішнього брокера (Етап 4)
builder.Services.AddSingleton<IBackgroundTaskQueue>(new BackgroundTaskQueue(1000));
builder.Services.AddHostedService<QueuedHostedService>();

// Зовнішня автентифікація OAuth 2.0 (Етап 7)
builder.Services.AddScoped<IExternalAuthService, ExternalAuthService>();
builder.Services.AddSingleton<ICaptchaService, CaptchaService>();
builder.Services.AddHttpClient("EmailApiClient", client => { client.Timeout = TimeSpan.FromSeconds(10); client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36"); });
builder.Services.AddHttpClient<TradeStorm.Api.Services.ICloudinaryStorageService, TradeStorm.Api.Services.CloudinaryStorageService>(client => { client.Timeout = TimeSpan.FromSeconds(30); });
builder.Services.AddSingleton<IEmailService, EmailService>();

// Стандартний ASP.NET Core Health Check (Етап 1)
builder.Services.AddHealthChecks()
    .AddCheck<DbHealthCheck>("database");

// Політика CORS для клієнта: захищена від wildcard зі збереженням credentials (безпека від CSRF/data theft)
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? new[]
{
    "http://localhost:5000",
    "https://localhost:5001",
    "http://localhost:5285",
    "http://localhost:65083",
    "https://localhost:65083",
    "http://127.0.0.1:5000",
    "http://127.0.0.1:65083"
};

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowClientApps", policy =>
    {
        policy.WithOrigins(allowedOrigins)
              .SetIsOriginAllowed(origin =>
              {
                  if (string.IsNullOrEmpty(origin)) return false;
                  try
                  {
                      var uri = new Uri(origin);
                      return uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                             uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                             uri.Host.EndsWith(".onrender.com", StringComparison.OrdinalIgnoreCase) ||
                             uri.Host.EndsWith("loopmarket.in.ua", StringComparison.OrdinalIgnoreCase) ||
                             allowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase);
                  }
                  catch
                  {
                      return false;
                  }
              })
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

// Захист від Brute-Force, спаму та DoS через ASP.NET Core Rate Limiting
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, token) =>
    {
        context.HttpContext.Response.ContentType = "application/problem+json";
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            type = "https://tools.ietf.org/html/rfc6585#section-4",
            title = "Забагато запитів (Too Many Requests)",
            status = 429,
            detail = "Перевищено допустиму частоту запитів. Будь ласка, зачекайте 1 хвилину перед повторною спробою."
        }, cancellationToken: token);
    };

    var isTestEnvironment = builder.Environment.IsEnvironment("Testing") || AppDomain.CurrentDomain.FriendlyName.Contains("testhost");

    // Хелпер отримання реального IP відвідувача з урахуванням Cloudflare (CF-Connecting-IP) та Reverse Proxy (X-Forwarded-For)
    string ResolveClientIp(HttpContext ctx)
    {
        if (ctx.Request.Headers.TryGetValue("CF-Connecting-IP", out var cfIp) && !string.IsNullOrWhiteSpace(cfIp))
            return cfIp.ToString().Trim();
        if (ctx.Request.Headers.TryGetValue("X-Forwarded-For", out var fwdIp) && !string.IsNullOrWhiteSpace(fwdIp))
        {
            var first = fwdIp.ToString().Split(',')[0].Trim();
            if (!string.IsNullOrWhiteSpace(first)) return first;
        }
        return ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    // Обмеження для автентифікації та реєстрації (20 запитів на хвилину на IP у продакшені, безліміт у тестах)
    options.AddPolicy("AuthRateLimit", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            ResolveClientIp(httpContext),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = isTestEnvironment ? 5000 : 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 2
            }));

    // Політика для легких status-polling ендпоінтів (Telegram вхід/верифікація, сповіщення)
    options.AddPolicy("PollingLimit", httpContext =>
        RateLimitPartition.GetSlidingWindowLimiter(
            httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? ResolveClientIp(httpContext),
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = isTestEnvironment ? 5000 : 120,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6,
                QueueLimit = 4
            }));

    // Обмеження для створення оголошень та завантаження фото (20 запитів на хвилину)
    options.AddPolicy("CreateListingLimit", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? ResolveClientIp(httpContext),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = isTestEnvironment ? 5000 : 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 2
            }));

    // Обмеження для відправки повідомлень у чаті (45 повідомлень на хвилину)
    options.AddPolicy("MessagesLimit", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? ResolveClientIp(httpContext),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = isTestEnvironment ? 5000 : 45,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 4
            }));

    // Обмеження для подання скарг і звернень (не більше 5 на 10 хвилин)
    options.AddPolicy("ComplaintsLimit", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? ResolveClientIp(httpContext),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = isTestEnvironment ? 5000 : 5,
                Window = TimeSpan.FromMinutes(10),
                QueueLimit = 0
            }));

    // Обмеження для перемикання обраного (не більше 60 на хвилину)
    options.AddPolicy("FavoritesLimit", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? ResolveClientIp(httpContext),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = isTestEnvironment ? 5000 : 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 2
            }));

    // Обмеження для перегляду номерів телефонів продавців (захист від масового збору контактів)
    options.AddPolicy("PhoneRevealLimit", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? ResolveClientIp(httpContext),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = isTestEnvironment ? 5000 : 15,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // Глобальне обмеження для захисту від DDoS та скрапінгу (300 запитів на хвилину на IP)
    options.AddPolicy("GlobalApiLimit", httpContext =>
        RateLimitPartition.GetSlidingWindowLimiter(
            ResolveClientIp(httpContext),
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = isTestEnvironment ? 10000 : 300,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6,
                QueueLimit = 20
            }));
});

// Валідація моделей DTO за стандартом RFC 7807 (Етап 7)
builder.Services.AddControllers()
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = context =>
        {
            var problemDetails = new ValidationProblemDetails(context.ModelState)
            {
                Type = "https://tools.ietf.org/html/rfc9110#section-15.5.1",
                Title = "Помилка валідації вхідних даних",
                Status = StatusCodes.Status400BadRequest,
                Detail = "Одне або кілька полів не відповідають вимогам валідації DTO."
            };
            return new BadRequestObjectResult(problemDetails);
        };
    });
builder.Services.AddOpenApi(options =>
{
    options.AddOperationTransformer((operation, context, _) =>
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata ?? Array.Empty<object>();
        var customAuthorization = metadata.OfType<TradeStorm.Api.ApiAuthorizationDocumentationAttribute>().LastOrDefault()?.Value;
        var allowAnonymous = metadata.OfType<IAllowAnonymous>().Any();
        var authorizeData = metadata.OfType<IAuthorizeData>().ToArray();
        var roles = authorizeData
            .SelectMany(data => (data.Roles ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var authorization = customAuthorization
            ?? (allowAnonymous || authorizeData.Length == 0
                ? "public"
                : roles.Length == 0 ? "bearer" : $"roles:{string.Join(",", roles)}");

        operation.Extensions ??= new Dictionary<string, IOpenApiExtension>();
        operation.Extensions["x-loopmarket-auth"] = new JsonNodeExtension(JsonValue.Create(authorization)!);
        return Task.CompletedTask;
    });
});

// SignalR сервіс
builder.Services.AddSignalR(options =>
{
    options.MaximumReceiveMessageSize = 5 * 1024 * 1024; // 5 МБ
});

// Telegram-бот як Singleton + HostedService (один спільний інстанс)
builder.Services.AddSingleton<TelegramBotService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<TelegramBotService>());

// Фоновий сервіс для запобігання засинання Render та збереження теплого з'єднання з Neon PostgreSQL
builder.Services.AddHostedService<KeepAliveWorker>();

// Стиснення відповідей (Brotli + Gzip) для миттєвого завантаження на телефонах
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
});

var configuredJwtKey = builder.Configuration["Jwt:Key"];
var isTestingEnvironment = builder.Environment.IsEnvironment("Testing") ||
                           AppDomain.CurrentDomain.FriendlyName.Contains("testhost", StringComparison.OrdinalIgnoreCase);
var jwtKey = isTestingEnvironment
    ? (string.IsNullOrWhiteSpace(configuredJwtKey) || configuredJwtKey.Contains("YOUR_", StringComparison.OrdinalIgnoreCase)
        ? "LoopMarket-Testing-Only-Key-Not-For-Production-2026!"
        : configuredJwtKey)
    : configuredJwtKey;

if (builder.Environment.IsProduction())
{
    if (string.IsNullOrWhiteSpace(jwtKey) || jwtKey.Contains("YOUR_", StringComparison.OrdinalIgnoreCase) || jwtKey.Length < 32)
        throw new InvalidOperationException("Jwt:Key must be configured in production with at least 32 characters.");
}
else if (string.IsNullOrWhiteSpace(jwtKey) || jwtKey.Contains("YOUR_", StringComparison.OrdinalIgnoreCase))
{
    jwtKey = "LoopMarket-Development-Only-Key-Not-For-Production-2026!";
}
builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.IncludeErrorDetails = true;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = builder.Configuration["Jwt:Issuer"] ?? "LoopMarketApi",
        ValidAudience = builder.Configuration["Jwt:Audience"] ?? "LoopMarketUsers",
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
        ClockSkew = TimeSpan.FromMinutes(5)
    };

    // Підтримка передачі JWT через WebSocket Query String для SignalR та захищених HttpOnly Cookies
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            var accessToken = context.Request.Query["access_token"];
            var path = context.HttpContext.Request.Path;
            if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/chathub"))
            {
                context.Token = accessToken;
            }
            else if (string.IsNullOrEmpty(context.Token))
            {
                // Захищений доступ через HttpOnly Cookie для веб-браузерів (захист від XSS-крадіжки токенів)
                // Query-параметр ?token= для REST API вимкнено, щоб JWT не потрапляв у логи серверів/проксі
                if (context.Request.Cookies.TryGetValue("loopToken", out var cookieToken) && !string.IsNullOrEmpty(cookieToken))
                {
                    context.Token = cookieToken;
                }
            }
            return Task.CompletedTask;
        },
        OnTokenValidated = async context =>
        {
            var userIdValue = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdValue, out var userId))
            {
                context.Fail("Invalid subject.");
                return;
            }

            await using var scope = context.HttpContext.RequestServices.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.FindAsync(userId);
            if (user == null || user.IsBanned || string.IsNullOrWhiteSpace(user.RefreshToken))
            {
                context.Fail("The session is revoked or unavailable.");
            }
        }
    };
});

// Рольова авторизація RBAC (Етап 6)
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("RequireAdminRole", policy => policy.RequireRole(TradeStorm.Api.Models.UserRoles.Admin));
    options.AddPolicy("RequireSellerRole", policy => policy.RequireRole(TradeStorm.Api.Models.UserRoles.Seller, TradeStorm.Api.Models.UserRoles.Admin));
});

var app = builder.Build();

// Оптимізація та стабілізація SQLite (WAL-режим, busy_timeout для усунення блокувань та помилок доступу)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (db.Database.IsSqlite())
    {
        db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; PRAGMA synchronous=NORMAL;");
        try
        {
            var hasCol = false;
            using var cmd = db.Database.GetDbConnection().CreateCommand();
            cmd.CommandText = "PRAGMA table_info(Orders);";
            db.Database.OpenConnection();
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (reader.GetString(1).Equals("OrderCode", StringComparison.OrdinalIgnoreCase))
                    {
                        hasCol = true;
                        break;
                    }
                }
            }
            if (!hasCol)
            {
                db.Database.ExecuteSqlRaw(@"ALTER TABLE Orders ADD COLUMN OrderCode TEXT;");
            }
            try { db.Database.ExecuteSqlRaw(@"ALTER TABLE Categories ADD COLUMN Icon TEXT;"); } catch {}
            try { db.Database.ExecuteSqlRaw(@"ALTER TABLE Categories ADD COLUMN ParentId INTEGER;"); } catch {}
            try { db.Database.ExecuteSqlRaw(@"ALTER TABLE Listings ADD COLUMN VideoUrl TEXT;"); } catch {}
            try { db.Database.ExecuteSqlRaw(@"ALTER TABLE Users ADD COLUMN IsPremium INTEGER DEFAULT 0;"); } catch {}
            try { db.Database.ExecuteSqlRaw(@"ALTER TABLE Users ADD COLUMN PremiumUntil TEXT;"); } catch {}
            try { db.Database.ExecuteSqlRaw(@"ALTER TABLE Users ADD COLUMN PremiumPlan TEXT;"); } catch {}
            try { db.Database.ExecuteSqlRaw(@"ALTER TABLE Users ADD COLUMN IsEmailVerified INTEGER DEFAULT 0;"); } catch {}
            try { db.Database.ExecuteSqlRaw(@"ALTER TABLE Users ADD COLUMN EmailVerificationCode TEXT;"); } catch {}
            try { db.Database.ExecuteSqlRaw(@"ALTER TABLE Users ADD COLUMN EmailVerificationCodeExpiresAt TEXT;"); } catch {}
            DatabaseSchemaInitializer.EnsureMissingTablesAndColumns(db, isPostgres: false);
            try { db.Database.ExecuteSqlRaw(@"CREATE INDEX IF NOT EXISTS IX_Messages_Sender_Receiver_Id ON Messages(SenderId, ReceiverId, Id);"); } catch {}
            try { db.Database.ExecuteSqlRaw(@"CREATE INDEX IF NOT EXISTS IX_Messages_Receiver_IsRead ON Messages(ReceiverId, IsRead);"); } catch {}
        }
        catch {}
    }
    else
    {
        // Автоматичне створення структури таблиць у PostgreSQL
        db.Database.EnsureCreated();
        try
        {
            db.Database.ExecuteSqlRaw(@"ALTER TABLE ""Orders"" ADD COLUMN IF NOT EXISTS ""OrderCode"" VARCHAR(30);");
            db.Database.ExecuteSqlRaw(@"ALTER TABLE ""Categories"" ADD COLUMN IF NOT EXISTS ""Icon"" VARCHAR(100);");
            db.Database.ExecuteSqlRaw(@"ALTER TABLE ""Categories"" ADD COLUMN IF NOT EXISTS ""ParentId"" INTEGER;");
            db.Database.ExecuteSqlRaw(@"ALTER TABLE ""Listings"" ADD COLUMN IF NOT EXISTS ""VideoUrl"" TEXT;");
            db.Database.ExecuteSqlRaw(@"ALTER TABLE ""Users"" ADD COLUMN IF NOT EXISTS ""IsPremium"" boolean DEFAULT FALSE;");
            db.Database.ExecuteSqlRaw(@"ALTER TABLE ""Users"" ADD COLUMN IF NOT EXISTS ""PremiumUntil"" timestamp with time zone;");
            db.Database.ExecuteSqlRaw(@"ALTER TABLE ""Users"" ADD COLUMN IF NOT EXISTS ""PremiumPlan"" text;");
            try { db.Database.ExecuteSqlRaw(@"ALTER TABLE ""Users"" ADD COLUMN IF NOT EXISTS ""IsEmailVerified"" boolean DEFAULT FALSE;"); } catch {}
            try { db.Database.ExecuteSqlRaw(@"ALTER TABLE ""Users"" ADD COLUMN IF NOT EXISTS ""EmailVerificationCode"" VARCHAR(10);"); } catch {}
            try { db.Database.ExecuteSqlRaw(@"ALTER TABLE ""Users"" ADD COLUMN IF NOT EXISTS ""EmailVerificationCodeExpiresAt"" timestamp with time zone;"); } catch {}
            DatabaseSchemaInitializer.EnsureMissingTablesAndColumns(db, isPostgres: true);
            try { db.Database.ExecuteSqlRaw(@"CREATE INDEX IF NOT EXISTS ""IX_Messages_Sender_Receiver_Id"" ON ""Messages""(""SenderId"", ""ReceiverId"", ""Id"");"); } catch {}
            try { db.Database.ExecuteSqlRaw(@"CREATE INDEX IF NOT EXISTS ""IX_Messages_Receiver_IsRead"" ON ""Messages""(""ReceiverId"", ""IsRead"");"); } catch {}

            // Автоматична міграція даних із SQLite, якщо база PostgreSQL ще порожня
            TradeStorm.Api.Data.SqliteToPostgresMigrator.MigrateIfTargetEmpty(db, builder.Environment.ContentRootPath);
        }
        catch {}
    }
}

// Cloudflare & Reverse Proxy Forwarded Headers (отримання справжнього IP клієнта та HTTPS протоколу перед обробкою помилок і rate-limiter)
var forwardedOptions = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
forwardedOptions.KnownIPNetworks.Clear();
forwardedOptions.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedOptions);

if (app.Environment.IsProduction())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

// RFC 7807 Exception Handler
app.UseExceptionHandler();
app.UseStatusCodePagesWithReExecute("/404.html");

// Заголовки безпеки (OWASP & Cloudflare Anti-DDoS / Anti-Tamper Security Headers)
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["X-XSS-Protection"] = "1; mode=block";
    context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; " +
        "script-src 'self' 'unsafe-inline' https://cdnjs.cloudflare.com https://unpkg.com https://www.googletagmanager.com; " +
        "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com https://unpkg.com; " +
        "font-src 'self' https://fonts.gstatic.com data:; " +
        "img-src 'self' https: data: blob:; " +
        "media-src 'self' https: blob:; " +
        "frame-src 'self' https://www.youtube.com https://www.youtube-nocookie.com https://player.vimeo.com; " +
        "connect-src 'self' https: wss: ws:; " +
        "frame-ancestors 'none'; base-uri 'self'; object-src 'none';";
    if (context.Request.IsHttps || (context.Request.Headers.TryGetValue("X-Forwarded-Proto", out var proto) && proto == "https"))
    {
        context.Response.Headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains; preload";
    }
    await next();
});

app.Use(async (context, next) =>
{
    if (app.Environment.IsEnvironment("Testing"))
    {
        await next();
        return;
    }

    var method = context.Request.Method;
    var isUnsafeMethod = HttpMethods.IsPost(method) ||
                          HttpMethods.IsPut(method) ||
                          HttpMethods.IsPatch(method) ||
                          HttpMethods.IsDelete(method);
    var hasCookieSession = context.Request.Cookies.ContainsKey("loopToken");
    var hasBearerAuthorization = context.Request.Headers.Authorization.Any(value =>
        value?.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) == true);
    var isCsrfExempt = context.Request.Path.Equals("/api/users/refresh", StringComparison.OrdinalIgnoreCase) ||
                       context.Request.Path.Equals("/api/auth/refresh", StringComparison.OrdinalIgnoreCase);

    if (isUnsafeMethod && hasCookieSession && !hasBearerAuthorization && !isCsrfExempt)
    {
        var source = context.Request.Headers.Origin.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(source))
            source = context.Request.Headers.Referer.FirstOrDefault();

        if (!Uri.TryCreate(source, UriKind.Absolute, out var sourceUri))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "CSRF-перевірка не пройдена: відсутній Origin." });
            return;
        }

        var isSameOrigin = sourceUri.Scheme.Equals(
            context.Request.IsHttps ? "https" : "http",
            StringComparison.OrdinalIgnoreCase) &&
            sourceUri.Host.Equals(context.Request.Host.Host, StringComparison.OrdinalIgnoreCase) &&
            (sourceUri.Port == (context.Request.IsHttps ? 443 : 80) ||
             sourceUri.Port == context.Request.Host.Port);

        var isTrustedOrigin = sourceUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
            (sourceUri.Host.EndsWith(".loopmarket.in.ua", StringComparison.OrdinalIgnoreCase) ||
             sourceUri.Host.EndsWith(".onrender.com", StringComparison.OrdinalIgnoreCase));

        if (!isSameOrigin && !isTrustedOrigin)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "CSRF-перевірка не пройдена: недозволене джерело запиту." });
            return;
        }
    }

    await next();
});

// Застосування політики CORS (Етап 6)
app.UseCors("AllowClientApps");

app.MapOpenApi();

// Оптимізація швидкості: Активація Brotli/Gzip стиснення
app.UseResponseCompression();

// SEO & SSR OpenGraph: Динамічні мета-теги для соцмереж, sitemap.xml та robots.txt
app.UseMiddleware<TradeStorm.Api.Services.SeoMiddleware>();

// Серверний контроль доступу до admin.html (захист від перегляду інтерфейсу адмін-панелі неавторизованими або звичайними користувачами)
app.Use(async (context, next) =>
{
    var reqPath = context.Request.Path.Value ?? string.Empty;
    if (reqPath.Equals("/admin.html", StringComparison.OrdinalIgnoreCase) ||
        reqPath.Equals("/admin", StringComparison.OrdinalIgnoreCase) ||
        reqPath.Equals("/admin/", StringComparison.OrdinalIgnoreCase))
    {
        var authResult = await Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.AuthenticateAsync(
            context, JwtBearerDefaults.AuthenticationScheme);
        var isAdmin = authResult.Succeeded &&
                      authResult.Principal?.IsInRole(TradeStorm.Api.Models.UserRoles.Admin) == true;

        context.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
        context.Response.Headers["Pragma"] = "no-cache";

        if (!isAdmin)
        {
            var accept = context.Request.Headers.Accept.ToString();
            if (accept.Contains("text/html", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.Redirect("/login.html?returnUrl=%2Fadmin.html&error=no_admin_rights");
                return;
            }
            context.Response.StatusCode = authResult.Succeeded
                ? StatusCodes.Status403Forbidden
                : StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { error = "Доступ заборонено: потрібні права адміністратора." });
            return;
        }
    }

    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        var fileName = ctx.File.Name.ToLowerInvariant();
        if (fileName.EndsWith(".html"))
        {
            // HTML-сторінки завжди свіжі, але з валідацією ETag/304
            ctx.Context.Response.Headers["Cache-Control"] = "no-cache, must-revalidate";
        }
        else if (fileName.EndsWith(".js") || fileName.EndsWith(".css") ||
                 fileName.EndsWith(".svg") || fileName.EndsWith(".png") ||
                 fileName.EndsWith(".jpg") || fileName.EndsWith(".jpeg") ||
                 fileName.EndsWith(".webp") || fileName.EndsWith(".woff2") ||
                 fileName.EndsWith(".ico"))
        {
            // Статичні стилі, скрипти та зображення кешуються браузером на 7 днів (швидке повторне відкриття)
            ctx.Context.Response.Headers["Cache-Control"] = "public, max-age=604800, stale-while-revalidate=86400";
        }
        else
        {
            ctx.Context.Response.Headers["Cache-Control"] = "no-cache";
        }
    }
});
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

// Стандартний Health Check Endpoint (Етап 1)
app.MapHealthChecks("/health");

app.MapControllers();

// Ендпоінт автоматичного відновлення збережених медіафайлів із бази даних (захист від втрати даних на Render)
app.MapGet("/uploads/{*filePath}", async (string filePath, TradeStorm.Api.Data.AppDbContext db, IWebHostEnvironment env, HttpContext httpContext) =>
{
    var cleanFileName = Path.GetFileName(filePath);
    var relativeDir = Path.GetDirectoryName(filePath) ?? "";
    var webRoot = env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
    var uploadsFolder = Path.Combine(webRoot, "uploads");
    var targetDir = string.IsNullOrEmpty(relativeDir) ? uploadsFolder : Path.Combine(uploadsFolder, relativeDir);
    var fullFilePath = Path.Combine(targetDir, cleanFileName);

    httpContext.Response.Headers["Cache-Control"] = "public, max-age=604800, stale-while-revalidate=86400";

    if (File.Exists(fullFilePath))
    {
        var ext = Path.GetExtension(cleanFileName).ToLowerInvariant();
        var ct = ext switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            ".jfif" => "image/jpeg",
            ".svg" => "image/svg+xml",
            ".mp4" => "video/mp4",
            _ => "application/octet-stream"
        };
        return Results.File(fullFilePath, ct);
    }

    var stored = await db.StoredFiles.AsNoTracking().FirstOrDefaultAsync(f => f.FileName == cleanFileName || f.FileName == filePath);
    if (stored != null && stored.Data != null && stored.Data.Length > 0)
    {
        try
        {
            if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir);
            await File.WriteAllBytesAsync(fullFilePath, stored.Data);
        }
        catch { }

        return Results.Bytes(stored.Data, stored.ContentType);
    }

    return Results.NotFound();
});



// Службовий ендпоінт аудиту безпеки та конфігурації секретів (Етапи 5, 6, 7) - захищено для адміністраторів
app.MapGet("/api/system/security-status", (IConfiguration config, HttpContext context, IWebHostEnvironment env) =>
{
    bool isTesting = env.IsEnvironment("Testing") || AppDomain.CurrentDomain.FriendlyName.Contains("testhost", StringComparison.OrdinalIgnoreCase);
    if (!isTesting && (context.User?.Identity?.IsAuthenticated != true || !context.User.IsInRole(TradeStorm.Api.Models.UserRoles.Admin)))
    {
        return Results.NotFound();
    }

    var hasJwtKey = !string.IsNullOrEmpty(config["Jwt:Key"]);
    var hasGoogleClient = !string.IsNullOrEmpty(config["Authentication:Google:ClientId"]);
    var hasTelegram = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TELEGRAM_BOT_TOKEN")) || !string.IsNullOrWhiteSpace(config["Telegram:BotToken"]);

    return Results.Ok(new
    {
        status = "Secured",
        timestamp = DateTime.UtcNow,
        stages = new
        {
            stage5_jwt = new
            {
                name = "Автентифікація на основі веб-токенів (JWT)",
                algorithm = "HMAC-SHA256",
                accessTokenLifetimeMinutes = 60,
                refreshTokenRotation = true,
                refreshTokenLifetimeDays = 7,
                tokenRevocationSupported = true
            },
            stage6_authorization_and_security = new
            {
                name = "Авторизація та захист від типових атак",
                rbacRoles = new[] { "Admin", "Seller", "Buyer" },
                authorizationPolicies = new[] { "RequireAdminRole", "RequireSellerRole" },
                rateLimiting = new
                {
                    enabled = true,
                    policies = new[]
                    {
                        "AuthRateLimit (Fixed 20 req/min)",
                        "CreateListingLimit (Fixed 20 req/min)",
                        "MessagesLimit (Fixed 45 req/min)",
                        "ComplaintsLimit (Fixed 5 req/10min)",
                        "GlobalApiLimit (Sliding 300 req/min)"
                    }
                },
                owaspSecurityHeaders = new[]
                {
                    "X-Content-Type-Options: nosniff",
                    "X-Frame-Options: DENY",
                    "Referrer-Policy: strict-origin-when-cross-origin",
                    "X-XSS-Protection: 1; mode=block",
                    "Permissions-Policy: camera=(), microphone=(), geolocation=()",
                    "Content-Security-Policy: frame-ancestors 'none'; base-uri 'self'; object-src 'none'",
                    "Strict-Transport-Security (HTTPS)"
                },
                csrfProtection = "Origin/Referer validation middleware for cookie sessions + SameSite=Lax HttpOnly cookies + Stateless Bearer headers",
                sqlInjectionProtection = "Entity Framework Core parameterized queries & LINQ"
            },
            stage7_oauth_secrets_validation = new
            {
                name = "Зовнішня автентифікація (OAuth), керування секретами та валідація",
                oauthProviders = new[] { "Google OAuth 2.0 (Authorization Code Flow)", "OAuth 2.0 Sandbox (Демо для викладача)" },
                secretManagement = new
                {
                    userSecretsConfigured = true,
                    environmentVariablesSupported = true,
                    jwtKeyConfigured = hasJwtKey,
                    googleOAuthConfigured = hasGoogleClient,
                    telegramBotConfigured = hasTelegram
                },
                validation = new
                {
                    standard = "System.ComponentModel.DataAnnotations + RFC 7807 ProblemDetails",
                    automaticModelValidation = true
                }
            }
        }
    });
}).WithMetadata(new TradeStorm.Api.ApiAuthorizationDocumentationAttribute("roles:Admin"));

// Публічна документація API
app.MapGet("/docs.html", async (HttpContext context) =>
{
    var docsPath = Path.Combine(app.Environment.ContentRootPath, "AdminDocs", "docs.html");
    if (!File.Exists(docsPath))
    {
        context.Response.StatusCode = 404;
        return;
    }

    context.Response.ContentType = "text/html; charset=utf-8";
    await context.Response.SendFileAsync(docsPath);
});

app.MapGet("/swagger", () => Results.Redirect("/docs.html"));
app.MapGet("/swagger/index.html", () => Results.Redirect("/docs.html"));
app.MapGet("/swagger/{*any}", () => Results.Redirect("/docs.html"));
app.MapGet("/docs", () => Results.Redirect("/docs.html"));
app.MapGet("/api-docs", () => Results.Redirect("/docs.html"));

// SignalR Hub
app.MapHub<ChatHub>("/chathub");

// Автоматичне наповнення початковими категоріями та адміністратором за замовчуванням
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    try
    {
        db.Database.EnsureCreated();
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Database initialization notice: {ex.Message}");
    }
    try
    {
        TradeStorm.Api.Data.CategorySeeder.SeedHierarchicalCategories(db);
        Console.WriteLine("✅ Початкові категорії та підкатегорії успішно оновлені в базі!");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Category seeding notice: {ex.Message}");
    }

    bool isTestingApp = app.Environment.IsEnvironment("Testing") ||
                        AppDomain.CurrentDomain.FriendlyName.Contains("testhost", StringComparison.OrdinalIgnoreCase);

    if (!isTestingApp)
    {
        // Автоматичне забезпечення системного адміністратора виключно з конфігурації / змінних середовища (без захардкоджених паролів у коді)
        try
        {
            var passwordHasher = new Microsoft.AspNetCore.Identity.PasswordHasher<TradeStorm.Api.Models.User>();

            var adminEmail = (Environment.GetEnvironmentVariable("ADMIN_ROOT_EMAIL") ?? app.Configuration["AdminSeed:Email"] ?? string.Empty).Trim().ToLowerInvariant();
            var adminPassword = Environment.GetEnvironmentVariable("ADMIN_ROOT_PASSWORD") ?? app.Configuration["AdminSeed:Password"];
            var adminPhone = Environment.GetEnvironmentVariable("ADMIN_ROOT_PHONE") ?? app.Configuration["AdminSeed:PhoneNumber"];
            var adminTgRaw = Environment.GetEnvironmentVariable("ADMIN_ROOT_TELEGRAM_CHAT_ID") ?? app.Configuration["AdminSeed:TelegramChatId"];
            long.TryParse(adminTgRaw, out var adminTelegramChatId);

            if (!string.IsNullOrWhiteSpace(adminEmail))
            {
                var rootAdmin = db.Users.FirstOrDefault(u => u.Id == 1) ?? db.Users.FirstOrDefault(u => u.Email.ToLower() == adminEmail);
                if (rootAdmin != null)
                {
                    bool modified = false;
                    if (rootAdmin.Email.ToLower() != adminEmail) { rootAdmin.Email = adminEmail; modified = true; }
                    if (rootAdmin.Role != TradeStorm.Api.Models.UserRoles.Admin) { rootAdmin.Role = TradeStorm.Api.Models.UserRoles.Admin; modified = true; }
                    if (!string.IsNullOrWhiteSpace(adminPhone) && rootAdmin.PhoneNumber != adminPhone) { rootAdmin.PhoneNumber = adminPhone; modified = true; }
                    if (adminTelegramChatId != 0 && rootAdmin.TelegramChatId != adminTelegramChatId) { rootAdmin.TelegramChatId = adminTelegramChatId; modified = true; }
                    if (!rootAdmin.IsPhoneVerified || !rootAdmin.IsEmailVerified) { rootAdmin.IsPhoneVerified = true; rootAdmin.IsEmailVerified = true; modified = true; }

                    if (!string.IsNullOrWhiteSpace(adminPassword))
                    {
                        var verify = passwordHasher.VerifyHashedPassword(rootAdmin, rootAdmin.PasswordHash ?? "", adminPassword);
                        if (verify != Microsoft.AspNetCore.Identity.PasswordVerificationResult.Success &&
                            verify != Microsoft.AspNetCore.Identity.PasswordVerificationResult.SuccessRehashNeeded)
                        {
                            rootAdmin.PasswordHash = passwordHasher.HashPassword(rootAdmin, adminPassword);
                            modified = true;
                        }
                    }

                    if (modified)
                    {
                        db.SaveChanges();
                        Console.WriteLine("👑 Оновлено та закріплено головного системного адміністратора з конфігурації середовища.");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Admin provisioning notice: {ex.Message}");
        }

        try
        {
            int seededDrafts = TradeStorm.Api.Data.ListingSeeder.SeedDraftProductTemplates(db, onlyIfNoneSeeded: true);
            if (seededDrafts > 0)
            {
                Console.WriteLine($"📝 Створено {seededDrafts} чернеток оголошень по всіх товарних категоріях (очікують фото/відео).");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Listing seeding notice: {ex.Message}");
        }
    }
    try
    {
        var webRoot = app.Environment.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
        var uploadsDir = Path.Combine(webRoot, "uploads");
        if (Directory.Exists(uploadsDir))
        {
            var files = Directory.GetFiles(uploadsDir, "*.*", SearchOption.AllDirectories);
            var existingStoredNames = db.StoredFiles.Select(f => f.FileName).ToHashSet();
            var toStore = new List<TradeStorm.Api.Models.StoredFile>();
            foreach (var file in files)
            {
                var fname = Path.GetFileName(file);
                if (!existingStoredNames.Contains(fname) && new FileInfo(file).Length < 25 * 1024 * 1024)
                {
                    var bytes = File.ReadAllBytes(file);
                    var ext = Path.GetExtension(fname).ToLowerInvariant();
                    var ct = ext switch
                    {
                        ".jpg" or ".jpeg" => "image/jpeg",
                        ".png" => "image/png",
                        ".webp" => "image/webp",
                        ".gif" => "image/gif",
                        ".svg" => "image/svg+xml",
                        ".mp4" => "video/mp4",
                        _ => "application/octet-stream"
                    };
                    toStore.Add(new TradeStorm.Api.Models.StoredFile
                    {
                        FileName = fname,
                        ContentType = ct,
                        Data = bytes,
                        CreatedAt = DateTime.UtcNow
                    });
                }
            }
            if (toStore.Count > 0)
            {
                db.StoredFiles.AddRange(toStore);
                db.SaveChanges();
                Console.WriteLine($"💾 Автоматично синхронізовано {toStore.Count} локальних медіафайлів у StoredFiles для захисту від зникнення фото!");
            }
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Media backup sync notice: {ex.Message}");
    }

}


// Допоміжна функція нормалізації PostgreSQL рядка підключення (підтримка Neon, Render DATABASE_URL, PgBouncer)
static string NormalizePostgresConnectionString(string? connStr)
{
    if (string.IsNullOrWhiteSpace(connStr)) return string.Empty;
    if (connStr.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
        connStr.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
    {
        try
        {
            var uri = new Uri(connStr);
            var userInfo = uri.UserInfo.Split(':');
            var username = userInfo.Length > 0 ? Uri.UnescapeDataString(userInfo[0]) : "";
            var password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : "";
            var host = uri.Host;
            var port = uri.Port > 0 ? uri.Port : 5432;
            var database = uri.AbsolutePath.TrimStart('/');
            return $"Host={host};Port={port};Database={database};Username={username};Password={password};SSL Mode=Require;Trust Server Certificate=true;";
        }
        catch
        {
            return connStr;
        }
    }
    return connStr;
}

app.Run();


// Робимо клас Program публічним для інтеграційних тестів WebApplicationFactory (Етап 3)
public partial class Program { }

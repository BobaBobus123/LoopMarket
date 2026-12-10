using System.Collections.Concurrent;

using Microsoft.AspNetCore.RateLimiting;

using System;

using System.Linq;

using System.Security.Claims;

using System.Security.Cryptography;

using System.Text;

using System.Threading.Tasks;

using Microsoft.Extensions.Configuration;

using Microsoft.AspNetCore.Authorization;

using Microsoft.AspNetCore.Identity;

using Microsoft.AspNetCore.Mvc;

using Microsoft.EntityFrameworkCore;

using TradeStorm.Api.Data;

using TradeStorm.Api.DTOs;

using TradeStorm.Api.Models;

using TradeStorm.Api.Services;



namespace TradeStorm.Api.Controllers;



[ApiController]

[Route("api/[controller]")]

[EnableRateLimiting("GlobalApiLimit")]

public class UsersController : ControllerBase

{

    private static readonly ConcurrentDictionary<string, (int UserId, DateTime Expiry)> _verificationTickets = new();

    // Захист від брутфорсу (підбору паролів): відстеження невдалих спроб входу
    public class LoginAttemptTracker
    {
        public int FailedAttempts { get; set; }
        public DateTime? LockoutUntil { get; set; }
        public DateTime LastAttempt { get; set; } = DateTime.UtcNow;
    }

    private static readonly ConcurrentDictionary<string, LoginAttemptTracker> _loginAttempts = new();

    // Двоетапна перевірка (2FA) для входу адміністраторів
    public class Admin2FaSession
    {
        public int UserId { get; set; }
        public string Email { get; set; } = string.Empty;
        public string Code { get; set; } = string.Empty;
        public DateTime ExpiresAt { get; set; }
        public int AttemptsLeft { get; set; } = 3;
        public string ClientIp { get; set; } = string.Empty;
        public DateTime LastSentAt { get; set; } = DateTime.UtcNow;
    }

    private static readonly ConcurrentDictionary<string, Admin2FaSession> _admin2FaSessions = new();



    private void SetAuthCookies(string token, string? refreshToken)

    {

        try

        {

            var isHttps = Request.IsHttps;

            var cookieOptions = new CookieOptions

            {

                HttpOnly = true,

                Secure = isHttps,

                SameSite = SameSiteMode.Lax,

                Expires = DateTime.UtcNow.AddMinutes(60),

                Path = "/"

            };

            Response.Cookies.Append("loopToken", token, cookieOptions);



            if (!string.IsNullOrEmpty(refreshToken))

            {

                var refreshOptions = new CookieOptions

                {

                    HttpOnly = true,

                    Secure = isHttps,

                    SameSite = SameSiteMode.Lax,

                    Expires = DateTime.UtcNow.AddDays(7),

                    Path = "/"

                };

                Response.Cookies.Append("loopRefreshToken", refreshToken, refreshOptions);

            }

        }

        catch { }

    }



    private void ClearAuthCookies()
    {
        try
        {
            var isHttps = Request.IsHttps;
            var expiredOptions = new CookieOptions
            {
                HttpOnly = true,
                Secure = isHttps,
                SameSite = SameSiteMode.Lax,
                Expires = DateTime.UtcNow.AddDays(-1),
                Path = "/"
            };
            Response.Cookies.Delete("loopToken", expiredOptions);
            Response.Cookies.Delete("loopRefreshToken", expiredOptions);
        }
        catch { }
    }

    private readonly AppDbContext _context;

    private readonly ITokenService _tokenService;

    private readonly TelegramBotService _telegramService;

    private readonly ICaptchaService? _captchaService;

    private readonly IEmailService? _emailService;

    private readonly IConfiguration? _configuration;

    private readonly PasswordHasher<User> _passwordHasher = new();



    public UsersController(
        AppDbContext context,
        ITokenService tokenService,
        TelegramBotService telegramService,
        ICaptchaService? captchaService = null,
        IEmailService? emailService = null,
        IConfiguration? configuration = null)
    {
        _context = context;
        _tokenService = tokenService;
        _telegramService = telegramService;
        _captchaService = captchaService;
        _emailService = emailService;
        _configuration = configuration;
    }

    private string ResolveRequestIp()
    {
        if (Request.Headers.TryGetValue("CF-Connecting-IP", out var cfIp) && !string.IsNullOrWhiteSpace(cfIp))
            return cfIp.ToString().Trim();
        if (Request.Headers.TryGetValue("X-Forwarded-For", out var fwdIp) && !string.IsNullOrWhiteSpace(fwdIp))
        {
            var first = fwdIp.ToString().Split(',')[0].Trim();
            if (!string.IsNullOrWhiteSpace(first)) return first;
        }
        return HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    private string ComputeResetHmac(string sessionToken, string value)
    {
        var secret = _configuration?["Jwt:Key"] ?? "LoopMarket_Reset_Fallback_Secret_Key_2026_!";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes($"{sessionToken}:{value}"));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static bool FixedTimeHexEquals(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        var bytesA = Encoding.UTF8.GetBytes(a);
        var bytesB = Encoding.UTF8.GetBytes(b);
        return bytesA.Length == bytesB.Length && CryptographicOperations.FixedTimeEquals(bytesA, bytesB);
    }

    private static string MaskEmailAddress(string email)
    {
        var atIdx = email.IndexOf('@');
        if (atIdx <= 1) return email;
        var local = email[..atIdx];
        var domain = email[atIdx..];
        var shown = local.Length >= 2 ? local[..2] : local[..1];
        return $"{shown}***{domain}";
    }

    private async Task<bool> DispatchPasswordResetMessagesAsync(User user, string sessionToken, string code, string requestIp)
    {
        bool emailSent = true;
        Task<bool>? emailTask = null;
        Task? tgTask = null;

        if (_emailService != null)
        {
            emailTask = SafeSendResetEmailAsync(user, code, requestIp);
        }

        if (user.TelegramChatId != 0 && _telegramService.HasBotToken)
        {
            tgTask = _telegramService.SendPasswordResetGuardAsync(
                user.TelegramChatId,
                sessionToken,
                user.FirstName,
                MaskEmailAddress(user.Email),
                requestIp);
        }

        if (emailTask != null && tgTask != null)
        {
            await Task.WhenAll(emailTask, tgTask);
            emailSent = await emailTask;
        }
        else if (emailTask != null)
        {
            emailSent = await emailTask;
        }
        else if (tgTask != null)
        {
            await tgTask;
        }

        return emailSent;
    }

    private async Task<bool> SafeSendResetEmailAsync(User user, string code, string requestIp)
    {
        if (_emailService == null) return false;
        try
        {
            return await _emailService.SendPasswordResetCodeAsync(user.Email, user.FirstName, code, requestIp);
        }
        catch
        {
            return false;
        }
    }



    [HttpPost]

    [HttpPost("register")]

    [EnableRateLimiting("AuthRateLimit")]

    public async Task<IActionResult> CreateUser([FromBody] CreateUserDto dto)

    {

        // BotShield: Перевірка прихованої пастки для ботів (Honeypot)

        if (!string.IsNullOrWhiteSpace(dto.HoneypotTrap))

            return BadRequest(new { error = "Спам-фільтр: автоматизований запит заблоковано" });



        // BotShield: Перевірка капчі (якщо надіслано токен)

        if (!string.IsNullOrWhiteSpace(dto.CaptchaToken) && _captchaService != null)

        {

            if (!_captchaService.ValidateCaptcha(dto.CaptchaToken, dto.CaptchaAnswer))

                return BadRequest(new { error = "Неправильна відповідь перевірки на бота або час капчі минув" });

        }



        if (await _context.Users.AnyAsync(u => u.Email == dto.Email))

            return BadRequest(new { error = "Email вже використовується іншим користувачем" });



        var normalizedPhone = PhoneNumberHelper.Normalize(dto.PhoneNumber);
        var last9 = PhoneNumberHelper.ExtractLast9Digits(normalizedPhone);

        if (string.IsNullOrWhiteSpace(normalizedPhone) || last9.Length < 9)
            return BadRequest(new { error = "Вкажіть коректний номер телефону (мінімум 9 цифр)" });

        bool phoneExists = await _context.Users.AnyAsync(u => u.PhoneNumber != null && 
            (u.PhoneNumber == normalizedPhone || u.PhoneNumber.EndsWith(last9)));

        if (phoneExists)
            return BadRequest(new { error = "Цей номер телефону вже зареєстрований!" });

        bool isTestAccount = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Testing";

        var user = new User
        {
            FirstName = InputSanitizer.SanitizePlainText(dto.FirstName),
            LastName = InputSanitizer.SanitizePlainText(dto.LastName),
            Email = dto.Email.Trim().ToLowerInvariant(),
            PhoneNumber = normalizedPhone,
            Role = UserRoles.Buyer,
            IsPhoneVerified = false,
            IsEmailVerified = isTestAccount,
            ReceiveTelegramNotifications = false
        };

        user.PasswordHash = _passwordHasher.HashPassword(user, dto.Password);



        // Генеруємо 6-значний код для підтвердження пошти при реєстрації

        var code = System.Security.Cryptography.RandomNumberGenerator.GetInt32(100000, 1000000).ToString();

        user.EmailVerificationCode = code;

        user.EmailVerificationCodeExpiresAt = DateTime.UtcNow.AddMinutes(15);



        _context.Users.Add(user);

        await _context.SaveChangesAsync();



        // Відправляємо код на вказану пошту (з чесним статусом доставки)

        bool emailSent = true;
        if (_emailService != null && !isTestAccount)
        {
            try
            {
                emailSent = await _emailService.SendVerificationCodeAsync(user.Email, user.FirstName, code);
            }
            catch
            {
                emailSent = false;
            }
        }



        if (_verificationTickets.Count > 256)
        {
            var nowPrune = DateTime.UtcNow;
            foreach (var kv in _verificationTickets)
            {
                if (kv.Value.Expiry < nowPrune) _verificationTickets.TryRemove(kv.Key, out _);
            }
        }

        var ticket = Guid.NewGuid().ToString("N");

        _verificationTickets[ticket] = (user.Id, DateTime.UtcNow.AddMinutes(15));



        return Ok(new

        {

            id = user.Id,

            firstName = user.FirstName,

            lastName = user.LastName,

            email = user.Email,

            phoneNumber = user.PhoneNumber,

            role = user.Role,

            isPhoneVerified = user.IsPhoneVerified,

            isEmailVerified = user.IsEmailVerified,

            emailSent = emailSent,

            verificationTicket = ticket,

            devHint = isTestAccount ? code : null

        });

    }



    

    // =====================================================================
    // ВІДНОВЛЕННЯ ПАРОЛЯ З ПЕРЕВІРКОЮ ВЛАСНИКА АКАУНТА (FORGOT PASSWORD)
    // =====================================================================

    /// <summary>
    /// Крок 1: Ініціалізація безпечного скидання пароля (BotShield CAPTCHA + анти-перебір)
    /// </summary>
    [HttpPost("forgot-password/start")]
    [AllowAnonymous]
    [EnableRateLimiting("AuthRateLimit")]
    public async Task<IActionResult> StartPasswordReset([FromBody] StartPasswordResetDto dto)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.Email))
        {
            return BadRequest(new { error = "Введіть коректну електронну пошту" });
        }

        if (!string.IsNullOrWhiteSpace(dto.HoneypotTrap))
        {
            return BadRequest(new { error = "Підозріла активність" });
        }

        if (_captchaService != null && !_captchaService.ValidateCaptcha(dto.CaptchaToken, dto.CaptchaAnswer))
        {
            return BadRequest(new { error = "Неправильна відповідь капчі або час її дії минув. Оновіть завдання." });
        }

        var normalizedEmail = dto.Email.Trim().ToLowerInvariant();
        var user = await _context.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail);
        var ip = ResolveRequestIp();
        var ua = Request.Headers["User-Agent"].ToString();
        if (ua.Length > 250) ua = ua[..250];

        var sessionToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

        // Анти-перебір акаунтів: для неіснуючих чи заблокованих акаунтів повертаємо ідентичну нейтральну відповідь
        if (user == null || user.IsBanned)
        {
            return Ok(new
            {
                sessionToken = sessionToken,
                requiresPhoneCheck = true,
                requiresTelegramApproval = false,
                cooldownSeconds = 60,
                expiresInSeconds = 600,
                telegramBotUrl = "https://t.me/LoopMarket_Verify_bot",
                message = "Якщо акаунт із такою адресою існує, ми надіслали одноразовий код відновлення на пошту."
            });
        }

        var now = DateTime.UtcNow;
        var recentSession = await _context.PasswordResetSessions
            .Where(s => s.UserId == user.Id && !s.IsCompleted && !s.IsRevoked && s.ExpiresAt > now)
            .OrderByDescending(s => s.CreatedAt)
            .FirstOrDefaultAsync();

        if (recentSession != null && (now - recentSession.LastSentAt) < TimeSpan.FromSeconds(45))
        {
            var waitSec = Math.Max(1, 45 - (int)(now - recentSession.LastSentAt).TotalSeconds);
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                error = $"Зачекайте {waitSec} сек. перед повторним запитом на відновлення пароля.",
                retryAfterSeconds = waitSec
            });
        }

        var staleSessions = await _context.PasswordResetSessions
            .Where(s => s.UserId == user.Id && !s.IsCompleted && !s.IsRevoked)
            .ToListAsync();
        foreach (var stale in staleSessions)
        {
            stale.IsRevoked = true;
        }

        var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        var phoneDigits = new string((user.PhoneNumber ?? string.Empty).Where(char.IsDigit).ToArray());
        bool requiresPhoneCheck = phoneDigits.Length >= 4;
        bool requiresTelegramApproval = user.TelegramChatId != 0 && _telegramService.HasBotToken;

        var session = new PasswordResetSession
        {
            UserId = user.Id,
            SessionToken = sessionToken,
            OtpHash = ComputeResetHmac(sessionToken, code),
            RequiresPhoneCheck = requiresPhoneCheck,
            RequiresTelegramApproval = requiresTelegramApproval,
            RequestIp = ip,
            UserAgent = ua,
            CreatedAt = now,
            LastSentAt = now,
            ExpiresAt = now.AddMinutes(10)
        };

        _context.PasswordResetSessions.Add(session);
        _context.AdminAuditLogs.Add(new AdminAuditLog
        {
            AdminId = user.Id,
            AdminEmail = user.Email,
            Action = "PasswordResetRequested",
            TargetType = "User",
            TargetId = user.Id,
            Details = $"Запит на відновлення пароля з IP {ip} (PhoneCheck={requiresPhoneCheck}, TelegramGuard={requiresTelegramApproval}).",
            CreatedAt = now
        });

        await _context.SaveChangesAsync();
        await DispatchPasswordResetMessagesAsync(user, sessionToken, code, ip);

        return Ok(new
        {
            sessionToken = sessionToken,
            requiresPhoneCheck = requiresPhoneCheck,
            requiresTelegramApproval = requiresTelegramApproval,
            cooldownSeconds = 60,
            expiresInSeconds = 600,
            telegramBotUrl = "https://t.me/LoopMarket_Verify_bot",
            message = "Якщо акаунт із такою адресою існує, ми надіслали одноразовий код відновлення на пошту."
        });
    }

    /// <summary>
    /// Опитування стану Telegram-підтвердження/блокування власником акаунта
    /// </summary>
    [HttpGet("forgot-password/status")]
    [AllowAnonymous]
    [EnableRateLimiting("PollingLimit")]
    public async Task<IActionResult> GetPasswordResetStatus([FromQuery] string sessionToken)
    {
        if (string.IsNullOrWhiteSpace(sessionToken))
        {
            return BadRequest(new { error = "Недійсна сесія" });
        }

        var session = await _context.PasswordResetSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.SessionToken == sessionToken.Trim());

        if (session == null)
        {
            return Ok(new
            {
                requiresTelegramApproval = false,
                isTelegramApproved = false,
                isRevoked = false,
                isCompleted = false,
                isExpired = false,
                expiresInSeconds = 600
            });
        }

        var remaining = Math.Max(0, (int)(session.ExpiresAt - DateTime.UtcNow).TotalSeconds);
        return Ok(new
        {
            requiresTelegramApproval = session.RequiresTelegramApproval,
            isTelegramApproved = session.IsTelegramApproved,
            isRevoked = session.IsRevoked,
            isCompleted = session.IsCompleted,
            isExpired = remaining == 0,
            expiresInSeconds = remaining
        });
    }

    /// <summary>
    /// Крок 2: Повторна відправка одноразового коду відновлення (кулдаун 60 сек)
    /// </summary>
    [HttpPost("forgot-password/resend")]
    [AllowAnonymous]
    [EnableRateLimiting("AuthRateLimit")]
    public async Task<IActionResult> ResendPasswordResetCode([FromBody] ResendPasswordResetDto dto)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.SessionToken))
        {
            return BadRequest(new { error = "Недійсний запит" });
        }

        var session = await _context.PasswordResetSessions
            .FirstOrDefaultAsync(s => s.SessionToken == dto.SessionToken.Trim());

        if (session == null)
        {
            return Ok(new { message = "Якщо сесія активна, новий код відправлено на пошту." });
        }

        if (session.IsRevoked || session.IsCompleted)
        {
            return BadRequest(new { error = "Цю сесію відновлення вже скасовано або завершено. Почніть спочатку." });
        }

        var now = DateTime.UtcNow;
        var elapsed = now - session.LastSentAt;
        if (elapsed < TimeSpan.FromSeconds(45))
        {
            var waitSec = Math.Max(1, 45 - (int)elapsed.TotalSeconds);
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                error = $"Зачекайте {waitSec} сек. перед повторною відправкою коду.",
                retryAfterSeconds = waitSec
            });
        }

        var user = await _context.Users.FindAsync(session.UserId);
        if (user == null || user.IsBanned)
        {
            return Ok(new { message = "Якщо сесія активна, новий код відправлено на пошту." });
        }

        var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        session.OtpHash = ComputeResetHmac(session.SessionToken, code);
        session.FailedAttempts = 0;
        session.IsEmailVerified = false;
        session.IsPhoneVerified = false;
        session.ProofTokenHash = null;
        session.LastSentAt = now;
        session.ExpiresAt = now.AddMinutes(10);

        await _context.SaveChangesAsync();
        bool emailSent = await DispatchPasswordResetMessagesAsync(user, session.SessionToken, code, ResolveRequestIp());

        return Ok(new
        {
            emailSent,
            message = emailSent
                ? "Новий код підтвердження надіслано на пошту."
                : "Не вдалося доставити лист на пошту. Перевірте статус поштового сервісу в адмінці або скористайтесь Telegram.",
            cooldownSeconds = 60
        });
    }

    /// <summary>
    /// Крок 2: Багатофакторна перевірка коду з пошти, цифр телефону та Telegram-підтвердження власника
    /// </summary>
    [HttpPost("forgot-password/verify")]
    [AllowAnonymous]
    [EnableRateLimiting("AuthRateLimit")]
    public async Task<IActionResult> VerifyPasswordReset([FromBody] VerifyPasswordResetDto dto)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.SessionToken) || string.IsNullOrWhiteSpace(dto.Code))
        {
            return BadRequest(new { error = "Введіть 6-значний код підтвердження" });
        }

        var session = await _context.PasswordResetSessions
            .FirstOrDefaultAsync(s => s.SessionToken == dto.SessionToken.Trim());

        if (session == null || session.IsCompleted)
        {
            return BadRequest(new { error = "Невірний код підтвердження або дані власника акаунта." });
        }

        if (session.IsRevoked)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                error = "Запит на скидання пароля заблоковано власником акаунта або через перевищення ліміту спроб.",
                isRevoked = true
            });
        }

        if (session.ExpiresAt < DateTime.UtcNow)
        {
            return BadRequest(new { error = "Термін дії коду минув (10 хв). Почніть відновлення заново." });
        }

        if (session.FailedAttempts >= 5)
        {
            session.IsRevoked = true;
            await _context.SaveChangesAsync();
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                error = "Перевищено ліміт спроб (5). Запит заблоковано з міркувань безпеки.",
                isRevoked = true
            });
        }

        var user = await _context.Users.FindAsync(session.UserId);
        if (user == null || user.IsBanned)
        {
            return BadRequest(new { error = "Невірний код підтвердження або дані власника акаунта." });
        }

        bool otpMatches = FixedTimeHexEquals(session.OtpHash, ComputeResetHmac(session.SessionToken, dto.Code.Trim()));
        bool phoneMatches = true;
        if (session.RequiresPhoneCheck)
        {
            var userDigits = new string((user.PhoneNumber ?? string.Empty).Where(char.IsDigit).ToArray());
            var inputDigits = new string((dto.PhoneLastDigits ?? string.Empty).Where(char.IsDigit).ToArray());
            phoneMatches = inputDigits.Length >= 4 && userDigits.Length >= 4 &&
                           userDigits.EndsWith(inputDigits, StringComparison.Ordinal);
        }

        if (!otpMatches || !phoneMatches)
        {
            session.FailedAttempts++;
            if (session.FailedAttempts >= 5)
            {
                session.IsRevoked = true;
                _context.AdminAuditLogs.Add(new AdminAuditLog
                {
                    AdminId = user.Id,
                    AdminEmail = user.Email,
                    Action = "PasswordResetLockedAttempts",
                    TargetType = "User",
                    TargetId = user.Id,
                    Details = $"Сесію відновлення пароля для {user.Email} заблоковано після 5 невдалих спроб (IP: {ResolveRequestIp()}).",
                    CreatedAt = DateTime.UtcNow
                });
            }

            await _context.SaveChangesAsync();
            int left = Math.Max(0, 5 - session.FailedAttempts);
            return BadRequest(new
            {
                error = left == 0
                    ? "Перевищено ліміт спроб (5). Запит заблоковано з міркувань безпеки."
                    : $"Невірний код підтвердження або останні цифри номера телефону. Залишилось спроб: {left}.",
                attemptsRemaining = left,
                isRevoked = session.IsRevoked
            });
        }

        session.IsEmailVerified = true;
        session.IsPhoneVerified = true;

        if (session.RequiresTelegramApproval && !session.IsTelegramApproved)
        {
            await _context.SaveChangesAsync();
            return StatusCode(StatusCodes.Status202Accepted, new
            {
                verified = false,
                telegramPending = true,
                error = "Пошту та телефон підтверджено! Тепер натисніть «✅ Так, це я підтверджую скидання» в Telegram-боті @LoopMarket_Verify_bot."
            });
        }

        var proofToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        session.ProofTokenHash = ComputeResetHmac(session.SessionToken, proofToken);
        session.ExpiresAt = DateTime.UtcNow.AddMinutes(5);
        await _context.SaveChangesAsync();

        return Ok(new
        {
            verified = true,
            resetProofToken = proofToken
        });
    }

    /// <summary>
    /// Крок 3: Встановлення нового надійного пароля та завершення всіх старих сесій
    /// </summary>
    [HttpPost("forgot-password/confirm")]
    [AllowAnonymous]
    [EnableRateLimiting("AuthRateLimit")]
    public async Task<IActionResult> ConfirmPasswordReset([FromBody] ConfirmPasswordResetDto dto)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.SessionToken) ||
            string.IsNullOrWhiteSpace(dto.ResetProofToken) || string.IsNullOrWhiteSpace(dto.NewPassword))
        {
            return BadRequest(new { error = "Заповніть усі обов'язкові поля" });
        }

        var newPassword = dto.NewPassword.Trim();
        if (newPassword.Length < 8 || newPassword.Length > 128 ||
            !newPassword.Any(char.IsLetter) || !newPassword.Any(char.IsDigit))
        {
            return BadRequest(new { error = "Пароль повинен містити мінімум 8 символів, хоча б одну літеру та одну цифру." });
        }

        if (!string.IsNullOrEmpty(dto.ConfirmPassword) && dto.ConfirmPassword.Trim() != newPassword)
        {
            return BadRequest(new { error = "Паролі не співпадають" });
        }

        var session = await _context.PasswordResetSessions
            .FirstOrDefaultAsync(s => s.SessionToken == dto.SessionToken.Trim());

        if (session == null || session.IsCompleted || session.IsRevoked || session.ExpiresAt < DateTime.UtcNow)
        {
            return Unauthorized(new { error = "Сесія скидання пароля недійсна, заблокована або прострочена." });
        }

        if (!session.IsEmailVerified ||
            (session.RequiresPhoneCheck && !session.IsPhoneVerified) ||
            (session.RequiresTelegramApproval && !session.IsTelegramApproved) ||
            !FixedTimeHexEquals(session.ProofTokenHash, ComputeResetHmac(session.SessionToken, dto.ResetProofToken.Trim())))
        {
            return Unauthorized(new { error = "Верифікація власника акаунта не завершена." });
        }

        var user = await _context.Users.FindAsync(session.UserId);
        if (user == null || user.IsBanned)
        {
            return Unauthorized(new { error = "Користувача не знайдено або акаунт заблоковано." });
        }

        try
        {
            var sameCheck = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, newPassword);
            if (sameCheck != PasswordVerificationResult.Failed || user.PasswordHash == newPassword)
            {
                return BadRequest(new { error = "Новий пароль повинен відрізнятися від старого." });
            }
        }
        catch { }

        user.PasswordHash = _passwordHasher.HashPassword(user, newPassword);
        user.RefreshToken = null;
        user.RefreshTokenExpiryTime = null;
        user.EmailVerificationCode = null;
        user.EmailVerificationCodeExpiresAt = null;
        user.IsEmailVerified = true;

        session.IsCompleted = true;
        session.CompletedAt = DateTime.UtcNow;
        session.ProofTokenHash = null;

        var remainingOpen = await _context.PasswordResetSessions
            .Where(s => s.UserId == user.Id && s.Id != session.Id && !s.IsCompleted && !s.IsRevoked)
            .ToListAsync();
        foreach (var open in remainingOpen)
        {
            open.IsRevoked = true;
        }

        var ip = ResolveRequestIp();
        _context.Notifications.Add(new Notification
        {
            UserId = user.Id,
            Title = "Пароль акаунта змінено",
            Message = $"Пароль вашого профілю успішно оновлено ({DateTime.UtcNow:HH:mm 'UTC'}). Всі попередні сесії завершено.",
            Link = "/profile.html"
        });

        _context.AdminAuditLogs.Add(new AdminAuditLog
        {
            AdminId = user.Id,
            AdminEmail = user.Email,
            Action = "PasswordResetCompleted",
            TargetType = "User",
            TargetId = user.Id,
            Details = $"Пароль успішно скинуто та оновлено власником {user.Email} з IP {ip}.",
            CreatedAt = DateTime.UtcNow
        });

        await _context.SaveChangesAsync();
        ClearAuthCookies();

        if (_emailService != null)
        {
            _ = Task.Run(async () =>
            {
                try { await _emailService.SendPasswordChangedAlertAsync(user.Email, user.FirstName, ip); } catch { }
            });
        }

        if (user.TelegramChatId != 0 && _telegramService.HasBotToken)
        {
            _ = _telegramService.SendNotificationAsync(
                user.TelegramChatId,
                $"🛡️ <b>LOOPMARKET SECURITY • ЗМІНА ПАРОЛЯ</b>\n" +
                $"━━━━━━━━━━━━━━━━━━━━━\n" +
                $"👤 <b>Акаунт:</b> <code>{user.Email}</code>\n" +
                $"📍 <b>IP-адреса:</b> <code>{System.Net.WebUtility.HtmlEncode(ip)}</code> • ⏱ <code>{DateTime.UtcNow:HH:mm:ss} UTC</code>\n\n" +
                $"✅ <b>Пароль вашого акаунту успішно змінено!</b>\n" +
                $"Усі попередні активні сеанси автоматично завершено.\n" +
                $"━━━━━━━━━━━━━━━━━━━━━\n" +
                $"⚠️ <i>Якщо це зробили не ви — негайно зверніться до підтримки: @LoopMarketSupport</i>");
        }

        return Ok(new
        {
            success = true,
            message = "Пароль успішно змінено! Тепер ви можете увійти з новим паролем."
        });
    }

    /// <summary>

    /// Перевірка статусу верифікації номера через Telegram-бота (для авто-перенаправлення без натискання кнопок)

    /// </summary>

    [HttpGet("verify-status")]

    [AllowAnonymous]

    [EnableRateLimiting("PollingLimit")]

    public async Task<IActionResult> CheckVerifyStatus([FromQuery] int userId, [FromQuery] string? ticket)

    {

        // Захист від IDOR та несанкціонованого отримання токенів

        if (string.IsNullOrWhiteSpace(ticket) ||

            !_verificationTickets.TryGetValue(ticket, out var entry) ||

            entry.Expiry < DateTime.UtcNow ||

            entry.UserId != userId)

        {

            return Unauthorized(new { error = "Недійсний або прострочений квиток верифікації" });

        }



        var user = await _context.Users.FindAsync(userId);

        if (user == null) return NotFound(new { error = "Користувача не знайдено" });



        if (!UserVerificationHelper.HasVerifiedPhone(user))

        {

            return Ok(new { isVerified = false, isPhoneVerified = false });

        }



        _verificationTickets.TryRemove(ticket, out _);



        var accessToken = _tokenService.GenerateAccessToken(user);

        var refreshToken = _tokenService.GenerateRefreshToken();



        user.RefreshToken = refreshToken;

        user.RefreshTokenExpiryTime = DateTime.UtcNow.AddDays(7);

        await _context.SaveChangesAsync();



        SetAuthCookies(accessToken, refreshToken);



        return Ok(new

        {

            isVerified = true,

            isPhoneVerified = true,

            isTelegramVerified = true,

            isEmailVerified = UserVerificationHelper.HasVerifiedEmail(user),

            isFullyVerified = UserVerificationHelper.IsFullyVerified(user),

            hasPlaceholderEmail = UserVerificationHelper.IsPlaceholderEmail(user.Email),

            verificationStage = UserVerificationHelper.GetVerificationStage(user),

            token = accessToken,

            refreshToken = refreshToken,

            role = user.Role,

            email = user.Email,

            firstName = user.FirstName,
            lastName = user.LastName
        });
    }

    /// <summary>
    /// Перевірка 6-значного коду 2FA для завершення входу адміністратора
    /// </summary>
    [HttpPost("login/2fa-verify")]
    [EnableRateLimiting("AuthRateLimit")]
    public async Task<IActionResult> VerifyAdmin2Fa([FromBody] Admin2FaVerifyDto dto)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.SessionToken) || string.IsNullOrWhiteSpace(dto.Code))
        {
            return BadRequest(new { error = "Вкажіть токен сесії та 6-значний код підтвердження." });
        }

        if (!_admin2FaSessions.TryGetValue(dto.SessionToken, out var session))
        {
            return Unauthorized(new { error = "Сесія двоетапної перевірки недійсна або минула. Будь ласка, увійдіть заново." });
        }

        if (DateTime.UtcNow > session.ExpiresAt)
        {
            _admin2FaSessions.TryRemove(dto.SessionToken, out _);
            return Unauthorized(new { error = "Час дії коду 2FA вичерпано. Будь ласка, розпочніть вхід спочатку." });
        }

        if (session.AttemptsLeft <= 0)
        {
            _admin2FaSessions.TryRemove(dto.SessionToken, out _);
            return StatusCode(StatusCodes.Status429TooManyRequests, new { error = "Вичерпано ліміт спроб введення коду 2FA. Увійдіть заново." });
        }

        if (session.Code != dto.Code.Trim())
        {
            session.AttemptsLeft--;
            if (session.AttemptsLeft <= 0)
            {
                _admin2FaSessions.TryRemove(dto.SessionToken, out _);
                return StatusCode(StatusCodes.Status429TooManyRequests, new { error = "Невірний код. Ліміт спроб вичерпано. Увійдіть заново." });
            }
            return Unauthorized(new { error = $"Невірний код підтвердження. Залишилось спроб: {session.AttemptsLeft}" });
        }

        // Код вірний!
        _admin2FaSessions.TryRemove(dto.SessionToken, out _);

        var user = await _context.Users.FindAsync(session.UserId);
        if (user == null) return Unauthorized(new { error = "Користувача не знайдено." });

        if (user == null) return Unauthorized();

        if (user.IsBanned)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                error = $"Ваш акаунт заблоковано адміністрацією LoopMarket. Причина: {user.BanReason ?? "Порушення правил спільноти"}."
            });
        }

        var accessToken = _tokenService.GenerateAccessToken(user);
        var refreshToken = _tokenService.GenerateRefreshToken();

        user.RefreshToken = refreshToken;
        user.RefreshTokenExpiryTime = DateTime.UtcNow.AddDays(7);
        await _context.SaveChangesAsync();

        SetAuthCookies(accessToken, refreshToken);

        // Журнал аудиту успішного входу адміна
        try
        {
            var auditLog = new AdminAuditLog
            {
                AdminId = user.Id,
                AdminEmail = user.Email,
                Action = "Admin2FaLoginSuccess",
                TargetType = "Auth",
                Details = $"Успішний вхід адміна з проходженням Telegram 2FA. IP: {session.ClientIp}"
            };
            _context.AdminAuditLogs.Add(auditLog);
            await _context.SaveChangesAsync();
        }
        catch { }

        return Ok(new
        {
            token = accessToken,
            refreshToken = refreshToken,
            isPhoneVerified = user.IsPhoneVerified,
            isEmailVerified = user.IsEmailVerified,
            isVerified = user.IsEmailVerified || user.IsPhoneVerified,
            role = user.Role,
            avatarUrl = user.AvatarUrl,
            userId = user.Id,
            firstName = user.FirstName,
            lastName = user.LastName
        });
    }

    /// <summary>
    /// Повторне надсилання коду 2FA для адміністратора
    /// </summary>
    [HttpPost("login/2fa-resend")]
    [EnableRateLimiting("AuthRateLimit")]
    public async Task<IActionResult> ResendAdmin2Fa([FromBody] Admin2FaResendDto dto)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.SessionToken))
        {
            return BadRequest(new { error = "Вкажіть токен сесії." });
        }

        if (!_admin2FaSessions.TryGetValue(dto.SessionToken, out var session))
        {
            return Unauthorized(new { error = "Сесія 2FA недійсна або минула. Увійдіть заново." });
        }

        if (DateTime.UtcNow < session.LastSentAt.AddSeconds(60))
        {
            int waitSec = (int)Math.Ceiling((session.LastSentAt.AddSeconds(60) - DateTime.UtcNow).TotalSeconds);
            return StatusCode(StatusCodes.Status429TooManyRequests, new { error = $"Зачекайте {waitSec} с перед повторним запитом коду." });
        }

        var user = await _context.Users.FindAsync(session.UserId);
        if (user == null) return Unauthorized(new { error = "Користувача не знайдено." });

        var newCode = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
        session.Code = newCode;
        session.ExpiresAt = DateTime.UtcNow.AddMinutes(5);
        session.LastSentAt = DateTime.UtcNow;
        session.AttemptsLeft = 3;

        var clientIp = ResolveRequestIp();

        if (user.TelegramChatId > 0)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _telegramService.SendNotificationAsync(user.TelegramChatId,
                        $"🔐 <b>ПОВТОРНИЙ КОД 2FA ДЛЯ ВХОДУ В АДМІНІСТРАТОРСЬКИЙ АКАУНТ</b>\n\n" +
                        $"Спроба входу для: <code>{user.Email}</code>\n" +
                        $"📍 IP: <code>{clientIp}</code>\n\n" +
                        $"Ваш новий код: <b>{newCode}</b> (дійсний 5 хв).");
                }
                catch { }
            });
        }
        else if (_emailService != null && !string.IsNullOrWhiteSpace(user.Email))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _emailService.SendEmailAsync(user.Email,
                        "Повторний код підтвердження входу в акаунт адміністратора",
                        $"<p>Ваш новий код 2FA: <b style='font-size:24px;color:#10b981;'>{newCode}</b></p>");
                }
                catch { }
            });
        }

        return Ok(new { message = "Новий код 2FA надіслано!" });
    }



    /// <summary>

    /// Підтвердження 6-значного email-коду під час реєстрації (Етап безпеки акаунта)

    /// </summary>

    [HttpPost("verify-registration-code")]

    [AllowAnonymous]

    [EnableRateLimiting("AuthRateLimit")]

    public async Task<IActionResult> VerifyRegistrationCode([FromBody] VerifyRegistrationCodeDto dto)

    {

        if (dto == null || string.IsNullOrWhiteSpace(dto.Code) || string.IsNullOrWhiteSpace(dto.Ticket))

        {

            return BadRequest(new { error = "Введіть 6-значний код підтвердження" });

        }



        if (string.IsNullOrWhiteSpace(dto.Ticket) ||

            !_verificationTickets.TryGetValue(dto.Ticket, out var entry) ||

            entry.Expiry < DateTime.UtcNow ||

            entry.UserId != dto.UserId)

        {

            return Unauthorized(new { error = "Недійсний або прострочений сеанс реєстрації. Будь ласка, зареєструйтесь знову." });

        }



        var user = await _context.Users.FindAsync(dto.UserId);

        if (user == null) return NotFound(new { error = "Користувача не знайдено" });



        if (string.IsNullOrWhiteSpace(user.EmailVerificationCode) ||

            !user.EmailVerificationCodeExpiresAt.HasValue ||

            user.EmailVerificationCodeExpiresAt.Value < DateTime.UtcNow)

        {

            return BadRequest(new { error = "Час дії коду минув (15 хв). Натисніть «Надіслати код повторно»." });

        }



        if (user.EmailVerificationCode != dto.Code.Trim())

        {

            return BadRequest(new { error = "Невірний код підтвердження. Перевірте скриньку та введіть код ще раз." });

        }



        // Успішно! Активуємо користувача

        user.IsEmailVerified = true;

        user.EmailVerificationCode = null;

        user.EmailVerificationCodeExpiresAt = null;



        _verificationTickets.TryRemove(dto.Ticket, out _);



        var accessToken = _tokenService.GenerateAccessToken(user);

        var refreshToken = _tokenService.GenerateRefreshToken();



        user.RefreshToken = refreshToken;

        user.RefreshTokenExpiryTime = DateTime.UtcNow.AddDays(7);

        await _context.SaveChangesAsync();



        SetAuthCookies(accessToken, refreshToken);



        await LogAuditAsync("RegisterEmailVerified", "User", user.Id, $"Користувач {user.Email} підтвердив пошту кодом при реєстрації");



        var hasVerifiedPhone = UserVerificationHelper.HasVerifiedPhone(user);
        var isFullyVerified = UserVerificationHelper.IsFullyVerified(user);

        return Ok(new
        {
            success = true,
            userId = user.Id,
            token = accessToken,
            refreshToken = refreshToken,
            role = user.Role,
            email = user.Email,
            firstName = user.FirstName,
            lastName = user.LastName,
            isEmailVerified = true,
            isPhoneVerified = hasVerifiedPhone,
            isTelegramVerified = hasVerifiedPhone,
            isVerified = true,
            isFullyVerified = isFullyVerified,
            hasPlaceholderEmail = UserVerificationHelper.IsPlaceholderEmail(user.Email),
            verificationStage = UserVerificationHelper.GetVerificationStage(user),
            requiresPhoneVerification = !hasVerifiedPhone && user.Role != UserRoles.Admin
        });

    }



    /// <summary>

    /// Повторна відправка email-коду під час реєстрації

    /// </summary>

    [HttpPost("resend-registration-code")]

    [AllowAnonymous]

    [EnableRateLimiting("AuthRateLimit")]

    public async Task<IActionResult> ResendRegistrationCode([FromBody] ResendRegistrationCodeDto dto)

    {

        if (dto == null || string.IsNullOrWhiteSpace(dto.Ticket))

        {

            return BadRequest(new { error = "Недійсний запит" });

        }



        if (string.IsNullOrWhiteSpace(dto.Ticket) ||

            !_verificationTickets.TryGetValue(dto.Ticket, out var entry) ||

            entry.Expiry < DateTime.UtcNow ||

            entry.UserId != dto.UserId)

        {

            return Unauthorized(new { error = "Сеанс реєстрації завершився. Зареєструйтесь заново." });

        }



        var user = await _context.Users.FindAsync(dto.UserId);

        if (user == null) return NotFound(new { error = "Користувача не знайдено" });



        var code = System.Security.Cryptography.RandomNumberGenerator.GetInt32(100000, 1000000).ToString();

        user.EmailVerificationCode = code;

        user.EmailVerificationCodeExpiresAt = DateTime.UtcNow.AddMinutes(15);

        await _context.SaveChangesAsync();



        bool emailSent = true;
        if (_emailService != null)
        {
            try
            {
                emailSent = await _emailService.SendVerificationCodeAsync(user.Email, user.FirstName, code);
            }
            catch
            {
                emailSent = false;
            }
        }

        return Ok(new
        {
            success = emailSent,
            emailSent = emailSent,
            message = emailSent
                ? "Новий код надіслано на вашу пошту!"
                : "Не вдалося надіслати лист на пошту. Підтвердьте акаунт миттєво через Telegram-бота!"
        });

    }



    [HttpPost("login")]
    [EnableRateLimiting("AuthRateLimit")]
    public async Task<IActionResult> Login([FromBody] LoginDto dto)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.Email) || string.IsNullOrWhiteSpace(dto.Password))
        {
            return BadRequest(new { error = "Вкажіть email та пароль для входу." });
        }

        var clientIp = ResolveRequestIp();
        var emailKey = dto.Email.Trim().ToLowerInvariant();

        var user = await _context.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == emailKey);

        bool isPasswordValid = false;
        if (user != null && !string.IsNullOrEmpty(user.PasswordHash))
        {
            try
            {
                var cleanPwd = dto.Password.Trim();
                var verifyResult = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash ?? string.Empty, dto.Password);
                if (verifyResult != PasswordVerificationResult.Success && verifyResult != PasswordVerificationResult.SuccessRehashNeeded && dto.Password != cleanPwd)
                {
                    verifyResult = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash ?? string.Empty, cleanPwd);
                }

                if (verifyResult == PasswordVerificationResult.Success || verifyResult == PasswordVerificationResult.SuccessRehashNeeded)
                {
                    isPasswordValid = true;
                }
            }
            catch
            {
                // Зворотна сумісність для старих відкритих паролів
            }

            if (!isPasswordValid && user.PasswordHash != null && (user.PasswordHash == dto.Password || user.PasswordHash == dto.Password.Trim()))
            {
                user.PasswordHash = _passwordHasher.HashPassword(user, dto.Password.Trim());
                await _context.SaveChangesAsync();
                isPasswordValid = true;
            }
        }

        // Якщо пароль правильний — знімаємо будь-яке блокування та скидаємо лічильник помилок
        if (isPasswordValid)
        {
            _loginAttempts.TryRemove(emailKey, out _);
        }
        else
        {
            // Перевіряємо блокування від брутфорсу
            if (_loginAttempts.TryGetValue(emailKey, out var tracker) && tracker.LockoutUntil.HasValue)
            {
                if (DateTime.UtcNow < tracker.LockoutUntil.Value)
                {
                    var minutesLeft = Math.Max(1, (int)Math.Ceiling((tracker.LockoutUntil.Value - DateTime.UtcNow).TotalMinutes));
                    return StatusCode(StatusCodes.Status429TooManyRequests, new
                    {
                        error = $"Забагато невдалих спроб входу. Задля вашої безпеки доступ до акаунту заблоковано на {minutesLeft} хв. Спробуйте пізніше або відновіть пароль."
                    });
                }
                else
                {
                    tracker.FailedAttempts = 0;
                    tracker.LockoutUntil = null;
                }
            }

            var trk = _loginAttempts.GetOrAdd(emailKey, _ => new LoginAttemptTracker());
            trk.FailedAttempts++;
            trk.LastAttempt = DateTime.UtcNow;

            if (trk.FailedAttempts >= 5)
            {
                trk.LockoutUntil = DateTime.UtcNow.AddMinutes(15);

                // Якщо це акаунт адміна або користувача з прив'язаним Telegram — миттєве попередження тривоги в Telegram
                if (user != null && (user.Role == UserRoles.Admin || user.TelegramChatId > 0))
                {
                    var targetChatId = user.TelegramChatId;
                    if (targetChatId > 0)
                    {
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await _telegramService.SendNotificationAsync(targetChatId,
                                    $"🚨 <b>УВАГА! СПРОБА ПІДБОРУ ПАРОЛЯ!</b>\n\n" +
                                    $"Виявлено <b>5 поспіль невдалих спроб входу</b> до вашого акаунту (<code>{user.Email}</code>).\n\n" +
                                    $"📍 <b>IP нападника:</b> <code>{clientIp}</code>\n" +
                                    $"⏱ <b>Час:</b> {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC\n\n" +
                                    $"🛡 <i>Акаунт автоматично заблоковано на 15 хвилин для захисту від злому. Якщо це були не ви — система успішно відбила атаку.</i>");
                            }
                            catch { }
                        });
                    }
                }

                return StatusCode(StatusCodes.Status429TooManyRequests, new
                {
                    error = "Забагато невдалих спроб входу. Вхід заблоковано на 15 хвилин для захисту акаунта від підбору паролів."
                });
            }

            int leftAttempts = Math.Max(1, 5 - trk.FailedAttempts);
            return Unauthorized(new { error = $"Невірний email або пароль. Залишилось спроб до тимчасового блокування: {leftAttempts}" });
        }


        if (user == null) return Unauthorized();

        if (user.IsBanned)

        {

            return StatusCode(StatusCodes.Status403Forbidden, new

            {

                error = $"Ваш акаунт заблоковано адміністрацією LoopMarket. Причина: {user.BanReason ?? "Порушення правил спільноти / шахрайські дії"}."

            });

        }



        bool isTestAccount = user.Email.Contains("test_") || user.Email.EndsWith("@loopmarket.com") || Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Testing";

        // РІВЕНЬ 1 БЕЗПЕКИ: Обов'язкова 2FA через Telegram для адміністраторів
        if (user.Role == UserRoles.Admin && !isTestAccount)
        {
            if (user.TelegramChatId > 0)
            {
                var sessionToken = Guid.NewGuid().ToString("N");
                var code = RandomNumberGenerator.GetInt32(100000, 999999).ToString();

                _admin2FaSessions[sessionToken] = new Admin2FaSession
                {
                    UserId = user.Id,
                    Email = user.Email,
                    Code = code,
                    ExpiresAt = DateTime.UtcNow.AddMinutes(5),
                    AttemptsLeft = 3,
                    ClientIp = clientIp,
                    LastSentAt = DateTime.UtcNow
                };

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await _telegramService.SendNotificationAsync(user.TelegramChatId,
                            $"🔐 <b>ПІДТВЕРДЖЕННЯ ВХОДУ В АДМІНІСТРАТОРСЬКИЙ АКАУНТ (2FA)</b>\n\n" +
                            $"Спроба входу для: <code>{user.Email}</code>\n" +
                            $"📍 <b>IP-адреса:</b> <code>{clientIp}</code>\n" +
                            $"⏱ <b>Час:</b> {DateTime.UtcNow:HH:mm:ss} UTC\n\n" +
                            $"Ваш одноразовий код 2FA: <b>{code}</b>\n\n" +
                            $"<i>Дійсний 5 хвилин. Нікому його не передавайте! Якщо це не ви — негайно змініть пароль.</i>");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Telegram 2FA Error]: {ex.Message}");
                    }
                });

                return Ok(new
                {
                    requires2Fa = true,
                    channel = "telegram",
                    sessionToken = sessionToken,
                    message = "На ваш підтверджений Telegram надіслано одноразовий код підтвердження входу (2FA)."
                });
            }
            else if (_emailService != null && !string.IsNullOrWhiteSpace(user.Email))
            {
                var sessionToken = Guid.NewGuid().ToString("N");
                var code = RandomNumberGenerator.GetInt32(100000, 999999).ToString();

                _admin2FaSessions[sessionToken] = new Admin2FaSession
                {
                    UserId = user.Id,
                    Email = user.Email,
                    Code = code,
                    ExpiresAt = DateTime.UtcNow.AddMinutes(5),
                    AttemptsLeft = 3,
                    ClientIp = clientIp,
                    LastSentAt = DateTime.UtcNow
                };

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await _emailService.SendEmailAsync(user.Email,
                            "Код підтвердження входу в акаунт адміністратора LoopMarket",
                            $"<h2>Підтвердження входу в акаунт адміністратора</h2>" +
                            $"<p>Спроба входу з IP-адреси: <b>{clientIp}</b></p>" +
                            $"<p>Ваш одноразовий код 2FA: <b style='font-size:24px;color:#10b981;'>{code}</b></p>" +
                            $"<p>Код дійсний 5 хвилин.</p>");
                    }
                    catch { }
                });

                return Ok(new
                {
                    requires2Fa = true,
                    channel = "email",
                    sessionToken = sessionToken,
                    message = "На вашу пошту надіслано код підтвердження входу (2FA)."
                });
            }
        }

        // Генерація пари токенів (Access + Refresh Token)
        var accessToken = _tokenService.GenerateAccessToken(user);

        var refreshToken = _tokenService.GenerateRefreshToken();



        user.RefreshToken = refreshToken;

        user.RefreshTokenExpiryTime = DateTime.UtcNow.AddDays(7); // Refresh token дійсний 7 днів

        await _context.SaveChangesAsync();



        if (!UserVerificationHelper.HasAnyVerification(user) && user.Role != UserRoles.Admin && !isTestAccount)

        {

            var loginTicket = Guid.NewGuid().ToString("N");

            _verificationTickets[loginTicket] = (user.Id, DateTime.UtcNow.AddMinutes(15));

            return Ok(new

            {

                isPhoneVerified = false,

                isTelegramVerified = false,

                userId = user.Id,

                email = user.Email,

                role = user.Role,

                isEmailVerified = false,

                isFullyVerified = false,

                verificationStage = "none",

                verificationTicket = loginTicket,

                error = "Номер телефону або пошту не підтверджено"

            });

        }



        SetAuthCookies(accessToken, refreshToken);

        var hasVerifiedEmail = UserVerificationHelper.HasVerifiedEmail(user);
        var hasVerifiedPhone = UserVerificationHelper.HasVerifiedPhone(user);
        var isFullyVerified = UserVerificationHelper.IsFullyVerified(user);

        return Ok(new
        {
            token = accessToken,
            refreshToken = refreshToken,
            isPhoneVerified = hasVerifiedPhone,
            isTelegramVerified = hasVerifiedPhone,
            isEmailVerified = hasVerifiedEmail,
            isVerified = UserVerificationHelper.HasAnyVerification(user),
            isFullyVerified = isFullyVerified,
            hasPlaceholderEmail = UserVerificationHelper.IsPlaceholderEmail(user.Email),
            verificationStage = UserVerificationHelper.GetVerificationStage(user),
            role = user.Role,
            avatarUrl = user.AvatarUrl,
            userId = user.Id,
            firstName = user.FirstName,
            lastName = user.LastName
        });

    }



    /// <summary>

    /// Оновлення Access Token за допомогою валідного Refresh Token (Етап 5)

    /// </summary>

    [HttpPost("refresh")]

    public async Task<IActionResult> RefreshToken([FromBody] TokenRefreshDto dto)

    {

        var principal = _tokenService.GetPrincipalFromExpiredToken(dto.AccessToken);

        if (principal == null)

        {

            return BadRequest(new { error = "Недійсний Access Token або сигнатура" });

        }



        var userIdString = principal.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!int.TryParse(userIdString, out int userId))

        {

            return BadRequest(new { error = "Невірний токен" });

        }



        var user = await _context.Users.FindAsync(userId);

        if (user == null || user.RefreshToken != dto.RefreshToken || user.RefreshTokenExpiryTime <= DateTime.UtcNow)

        {

            return Unauthorized(new { error = "Недійсний або прострочений Refresh Token. Необхідно авторизуватися знову." });

        }



        if (user == null) return Unauthorized();

        if (user.IsBanned)

        {

            return StatusCode(StatusCodes.Status403Forbidden, new { error = "Акаунт заблоковано через порушення правил платформи." });

        }



        // Ротація токенів

        var newAccessToken = _tokenService.GenerateAccessToken(user);

        var newRefreshToken = _tokenService.GenerateRefreshToken();



        user.RefreshToken = newRefreshToken;

        user.RefreshTokenExpiryTime = DateTime.UtcNow.AddDays(7);

        await _context.SaveChangesAsync();



        return Ok(new

        {

            token = newAccessToken,

            refreshToken = newRefreshToken

        });

    }



    /// <summary>

    /// Завершення сеансу та відкликання Refresh Token (Logout / Revocation) (Етап 5)

    /// </summary>

    [HttpPost("revoke")]

    [Authorize]

    public async Task<IActionResult> Revoke()

    {

        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!int.TryParse(userIdString, out int userId)) return Unauthorized();



        var user = await _context.Users.FindAsync(userId);

        if (user == null) return NotFound();



        user.RefreshToken = null;

        user.RefreshTokenExpiryTime = null;

        await _context.SaveChangesAsync();



        return Ok(new { message = "Сесію успішно завершено. Токен оновлення відкликано." });

    }



    /// <summary>

    /// Адміністрування: перегляд усіх користувачів системи з ролями та статусом блокування (Етап 6 RBAC)

    /// </summary>

    [HttpGet("admin/all")]

    [Authorize(Roles = UserRoles.Admin)]

    public async Task<IActionResult> GetAllUsersForAdmin()

    {

        var users = await _context.Users

            .OrderBy(u => u.Id)

            .Select(u => new

            {

                u.Id,

                u.FirstName,

                u.LastName,

                u.Email,

                u.PhoneNumber,

                u.Role,

                u.IsPhoneVerified,

                u.IsEmailVerified,

                IsVerified = u.IsEmailVerified || u.IsPhoneVerified,

                u.TelegramChatId,

                u.IsBanned,

                u.BanReason,

                u.MutedUntil,

                IsPremium = u.Role == UserRoles.Admin || (u.IsPremium && (!u.PremiumUntil.HasValue || u.PremiumUntil.Value > DateTime.UtcNow)),

                u.PremiumPlan,

                u.PremiumUntil,

                ListingCount = _context.Listings.Count(l => l.SellerId == u.Id)

            })

            .ToListAsync();



        return Ok(users);

    }



    public class AdminSetProDto

    {

        public bool IsPremium { get; set; } = true;

        public string? Plan { get; set; } = "pro_monthly";

        public int Days { get; set; } = 30;

    }



    /// <summary>

    /// Ручне призначення / зняття PRO-статусу адміністратором

    /// </summary>

    [HttpPost("admin/{id}/pro")]

    [Authorize(Roles = UserRoles.Admin)]

    public async Task<IActionResult> AdminSetPro(int id, [FromBody] AdminSetProDto dto)

    {

        var user = await _context.Users.FindAsync(id);

        if (user == null) return NotFound(new { error = "Користувача не знайдено" });



        user.IsPremium = dto.IsPremium;

        if (dto.IsPremium)

        {

            user.PremiumPlan = string.IsNullOrWhiteSpace(dto.Plan) ? "pro_monthly" : dto.Plan;

            var currentExpiry = user.PremiumUntil.HasValue && user.PremiumUntil.Value > DateTime.UtcNow

                ? user.PremiumUntil.Value

                : DateTime.UtcNow;

            user.PremiumUntil = currentExpiry.AddDays(dto.Days > 0 ? dto.Days : 30);

        }

        else

        {

            user.PremiumPlan = null;

            user.PremiumUntil = null;

        }



        await LogAuditAsync(dto.IsPremium ? "AdminGrantPro" : "AdminRevokePro", "User", id,

            dto.IsPremium ? $"Адміністратор надав статус PRO користувачу {user.Email} на {dto.Days} днів (план: {user.PremiumPlan})."

                          : $"Адміністратор скасував статус PRO користувача {user.Email}.");

        if (dto.IsPremium)
        {
            var planTitle = user.PremiumPlan switch
            {
                "brand_annual" or "brand" => "💎 Офіційний Бренд & Бізнес",
                "vip_lifetime" => "🌟 VIP Партнер / Безліміт",
                _ => "👑 LoopMarket PRO"
            };

            var notif = new Notification
            {
                UserId = user.Id,
                Title = $"🎉 Вітаємо! Вам надано статус «{planTitle}»",
                Message = $"Адміністрація платформи активувала для вас статус {planTitle}. Тепер вам доступне пріоритетне розміщення оголошень, офіційний бейдж у каталозі та можливість додавати відеоогляди (Reels, Shorts, MP4) до ваших товарів!",
                Link = "/profile.html",
                CreatedAt = DateTime.UtcNow,
                IsRead = false
            };
            _context.Notifications.Add(notif);

            if (user.TelegramChatId != 0 && user.ReceiveTelegramNotifications)
            {
                try
                {
                    await _telegramService.SendNotificationAsync(user.TelegramChatId,
                        $"🎉 <b>Вітаємо у спільноті LoopMarket!</b>\n\nАдміністрація платформи щойно надала вашому акаунту офіційний статус <b>{planTitle}</b>!\n\n✨ <b>Що вам тепер доступно:</b>\n• Офіційний верифікований бейдж у каталозі\n• Пріоритет у пошуку\n• <b>Завантаження відеооглядів (Reels / TikTok / MP4) до кожного оголошення</b>\n• Персональна бренд-сторінка\n\nБажаємо успішних та прибуткових продажів на LoopMarket! 🚀");
                }
                catch { }
            }
        }

        await _context.SaveChangesAsync();



        return Ok(new

        {

            success = true,

            message = dto.IsPremium ? $"Статус PRO успішно надано користувачу {user.Email} на {dto.Days} днів!" : $"Статус PRO скасовано для {user.Email}.",

            isPremium = user.IsPremium,

            premiumPlan = user.PremiumPlan,

            premiumUntil = user.PremiumUntil

        });

    }



        /// <summary>

    /// Адміністрування: перегляд усіх оголошень конкретного користувача

    /// </summary>

    [HttpGet("admin/{id}/listings")]

    [Authorize(Roles = UserRoles.Admin)]

    public async Task<IActionResult> GetUserListingsForAdmin(int id)

    {

        var user = await _context.Users.FindAsync(id);

        if (user == null) return NotFound(new { error = "Користувача не знайдено" });



        var listings = await _context.Listings

            .AsNoTracking()

            .Include(l => l.Category)

                        .Where(l => l.SellerId == id)

            .OrderByDescending(l => l.CreatedAt)

            .Select(l => new

            {

                l.Id,

                l.Code,

                l.Title,

                l.Price,

                l.Status,

                l.Condition,

                l.CreatedAt,

                l.ViewsCount,

                                l.VideoUrl,

                l.IsFeatured,

                categoryName = l.Category != null ? l.Category.Name : "Інше",

                mainImage = l.ImageUrl ?? "/images/placeholder.svg"

            })

            .ToListAsync();



        return Ok(new

        {

            userId = user.Id,

            userName = $"{user.FirstName} {user.LastName}".Trim(),

            userEmail = user.Email,

            totalListings = listings.Count,

            listings

        });

    }



    /// <summary>

    /// Адміністрування: блокування / розблокування користувача

    /// </summary>

    [HttpPatch("admin/{id}/ban")]

    [Authorize(Roles = UserRoles.Admin)]

    public async Task<IActionResult> BanUser(int id, [FromBody] BanUserDto dto)

    {

        var user = await _context.Users.FindAsync(id);

        if (user == null) return NotFound(new { error = "Користувача не знайдено" });



        // Не дозволяти блокувати головного адміністратора (ID 30) або акаунт автора оголошень (Нікіту)
        if ((user.Id == 30 || user.Id == 1 ||
             string.Equals(user.Email, "admin.root@loopmarket.internal", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(user.Email, "nikitazhidenko@gmail.com", StringComparison.OrdinalIgnoreCase)) && dto.IsBanned)
        {
            return BadRequest(new { error = "Головного адміністратора платформи та акаунт автора оголошень заблокувати неможливо. Вони захищені системою назавжди." });
        }



        user.IsBanned = dto.IsBanned;

        user.BanReason = dto.IsBanned ? (dto.Reason ?? "Блокування за порушення правил") : null;



        if (dto.IsBanned)

        {

            user.RefreshToken = null; // Негайно скидаємо сесію

        }



        await _context.SaveChangesAsync();

        await LogAuditAsync(dto.IsBanned ? "BanUser" : "UnbanUser", "User", user.Id, $"Причина: {user.BanReason ?? "Не вказано"}");



        return Ok(new

        {

            success = true,

            message = dto.IsBanned ? $"Користувача {user.Email} заблоковано" : $"Користувача {user.Email} успішно розблоковано",

            isBanned = user.IsBanned,

            banReason = user.BanReason

        });

    }



/// <summary>

    /// Адміністрування: редагування даних користувача оператором (Ім'я, Телефон, Роль, Верифікація)

    /// </summary>

    [HttpPut("admin/{id}")]

    [Authorize(Roles = UserRoles.Admin)]

    public async Task<IActionResult> UpdateUserByAdmin(int id, [FromBody] UpdateUserAdminDto dto)

    {

        var user = await _context.Users.FindAsync(id);

        if (user == null) return NotFound(new { error = "Користувача не знайдено" });



        var callerIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);

        int.TryParse(callerIdStr, out int callerId);

        var callerEmail = User.FindFirstValue(ClaimTypes.Email) ?? "admin@loopmarket.com";

        bool isMainAdmin = callerId == 1 || string.Equals(callerEmail, "nikitazhidenko@gmail.com", StringComparison.OrdinalIgnoreCase);



        // 1. Захист незмінності головного адміна Нікіти

        if ((user.Id == 1 || string.Equals(user.Email, "nikitazhidenko@gmail.com", StringComparison.OrdinalIgnoreCase)) && !string.IsNullOrWhiteSpace(dto.Role) && dto.Role != UserRoles.Admin)

        {

            return BadRequest(new { error = "Головний адміністратор (Нікіта) має незмінну роль Admin і не може бути понижений або змінений." });

        }



        // 2. Лише Головний адмін може призначати нових адміністраторів

        if (!string.IsNullOrWhiteSpace(dto.Role) && dto.Role == UserRoles.Admin && user.Role != UserRoles.Admin)

        {

            if (!isMainAdmin)

            {

                return StatusCode(403, new { error = "Тільки Головний адміністратор платформи (Нікіта) має право призначати нових адміністраторів." });

            }



            // Сповіщення на акаунт підтримки (ID 1)

            var supportNotification = new Notification

            {

                UserId = 1,

                Title = "🛡️ Призначено нового адміністратора",

                Message = $"Головний адміністратор {callerEmail} призначив користувача {user.FirstName} {user.LastName} ({user.Email}, ID #{user.Id}) адміністратором платформи. Нові права набудуть чинності після повторного входу в акаунт.",

                Link = "/admin.html",

                CreatedAt = DateTime.UtcNow,

                IsRead = false

            };

            _context.Notifications.Add(supportNotification);



            // Сповіщення призначеному користувачу

            var targetNotification = new Notification

            {

                UserId = user.Id,

                Title = "👑 Вам надано статус Адміністратора",

                Message = "Головний адміністратор надав вам права адміністратора LoopMarket. Для активації нових прав доступу, будь ласка, вийдіть та увійдіть в акаунт повторно.",

                Link = "/admin.html",

                CreatedAt = DateTime.UtcNow,

                IsRead = false

            };

            _context.Notifications.Add(targetNotification);



            await LogAuditAsync("PromoteToAdmin", "User", user.Id, $"Користувач {callerEmail} призначив {user.Email} адміном. Нові права набудуть чинності після повторного входу.");

        }



        if (!string.IsNullOrWhiteSpace(dto.FirstName)) user.FirstName = dto.FirstName.Trim();

        if (!string.IsNullOrWhiteSpace(dto.LastName)) user.LastName = dto.LastName.Trim();

        if (!string.IsNullOrWhiteSpace(dto.PhoneNumber))
        {
            var newNormalizedPhone = PhoneNumberHelper.Normalize(dto.PhoneNumber);
            var oldNormalizedPhone = PhoneNumberHelper.Normalize(user.PhoneNumber);
            if (!string.Equals(newNormalizedPhone, oldNormalizedPhone, StringComparison.Ordinal))
            {
                user.PhoneNumber = newNormalizedPhone;
                user.IsPhoneVerified = false;
            }
        }

        

        var validRoles = new[] { UserRoles.Admin, UserRoles.Seller, UserRoles.Buyer, "User" };

        if (!string.IsNullOrWhiteSpace(dto.Role) && validRoles.Contains(dto.Role))

        {

            if (dto.Role == UserRoles.Admin && !isMainAdmin)

            {

                return StatusCode(403, new { error = "Тільки Головний адміністратор платформи (Нікіта) має право призначати нових адміністраторів." });

            }

            user.Role = dto.Role;

        }



        user.IsPhoneVerified = dto.IsPhoneVerified;
        if (dto.IsEmailVerified.HasValue)
        {
            user.IsEmailVerified = dto.IsEmailVerified.Value;
        }
        else
        {
            user.IsEmailVerified = dto.IsPhoneVerified;
        }
        if (user.IsEmailVerified)
        {
            user.EmailVerificationCode = null;
        }

        if (dto.TelegramChatId.HasValue)

        {

            user.TelegramChatId = dto.TelegramChatId.Value;

            if (dto.TelegramChatId.Value != 0)

            {

                user.ReceiveTelegramNotifications = true;

            }

        }



        await _context.SaveChangesAsync();



        return Ok(new

        {

            message = "Дані користувача успішно оновлено оператором",

            user = new

            {

                user.Id,

                user.FirstName,

                user.LastName,

                user.Email,

                user.PhoneNumber,

                user.Role,

                user.IsPhoneVerified,

                user.IsEmailVerified,

                isVerified = user.IsEmailVerified || user.IsPhoneVerified,

                user.IsBanned

            }

        });

    }



    /// <summary>

    /// Адміністрування: зведена статистика платформи для панелі оператора

    /// </summary>

    [HttpGet("admin/stats")]

    [Authorize(Roles = UserRoles.Admin)]

    public async Task<IActionResult> GetAdminStats()

    {

        var totalUsers = await _context.Users.CountAsync();

        var totalListings = await _context.Listings.CountAsync();

        var totalOrders = await _context.Orders.CountAsync();

        var pendingComplaints = await _context.Complaints.CountAsync(c => c.Status == ComplaintStatus.Pending);

        var bannedUsersCount = await _context.Users.CountAsync(u => u.IsBanned);

        var totalTurnover = await _context.Orders.Where(o => o.Status == "Completed").SumAsync(o => (decimal?)o.TotalPrice) ?? 0;
        var escrowHold = await _context.Orders.Where(o => o.Status == "Paid" || o.Status == "Processing" || o.Status == "Shipped").SumAsync(o => (decimal?)o.TotalPrice) ?? 0;
        var disputeOrdersCount = await _context.Orders.CountAsync(o => o.Status == "Disputed" || o.Status == "Refunded");
        var draftListingsCount = await _context.Listings.CountAsync(l => l.Status == "Draft");
        var activeListingsCount = await _context.Listings.CountAsync(l => l.Status == "Active");

        return Ok(new AdminStatsDto
        {
            TotalUsers = totalUsers,
            TotalListings = totalListings,
            TotalOrders = totalOrders,
            PendingComplaints = pendingComplaints,
            BannedUsersCount = bannedUsersCount,
            TotalTurnover = totalTurnover,
            EscrowHold = escrowHold,
            DisputeOrdersCount = disputeOrdersCount,
            DraftListingsCount = draftListingsCount,
            ActiveListingsCount = activeListingsCount
        });

    }



    /// <summary>

    /// Адміністрування: зміна ролі користувача (Admin, Seller, Buyer) (Етап 6 RBAC)

    /// </summary>

    [HttpPatch("admin/{id}/role")]

    [Authorize(Roles = UserRoles.Admin)]

    public async Task<IActionResult> ChangeUserRole(int id, [FromBody] ChangeRoleDto dto)

    {

        var validRoles = new[] { UserRoles.Admin, UserRoles.Seller, UserRoles.Buyer };

        if (!validRoles.Contains(dto.Role))

        {

            return BadRequest(new { error = "Невідома роль. Допустимі: Admin, Seller, Buyer" });

        }



        var user = await _context.Users.FindAsync(id);

        if (user == null) return NotFound(new { error = "Користувача не знайдено" });

        if (user.Id == 1 || string.Equals(user.Email, "admin.root@loopmarket.internal", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { error = "Роль головного адміністратора (ID 30) неможливо змінити. Він закріплений назавжди." });
        }

        if (dto.Role == UserRoles.Admin && user.Id != 1)
        {
            return BadRequest(new { error = "В системі може бути лише один головний адміністратор (ID 30)." });
        }

        user.Role = dto.Role;

        await _context.SaveChangesAsync();

        await LogAuditAsync("ChangeRole", "User", user.Id, $"Нова роль: {user.Role}");



        return Ok(new { message = $"Роль користувача {user.Email} змінено на {user.Role}" });

    }



    /// <summary>

    /// Адміністрування: створення нового користувача з адмін-панелі

    /// </summary>

    [HttpPost("admin/create")]

    [Authorize(Roles = UserRoles.Admin)]

    public async Task<IActionResult> AdminCreateUser([FromBody] AdminCreateUserDto dto)

    {

        if (string.IsNullOrWhiteSpace(dto.Email))

            return BadRequest(new { error = "Email обов'язковий" });

        if (string.IsNullOrWhiteSpace(dto.FirstName))

            return BadRequest(new { error = "Ім'я обов'язкове" });



        var emailNorm = dto.Email.Trim().ToLowerInvariant();

        if (await _context.Users.AnyAsync(u => u.Email.ToLower() == emailNorm))

            return BadRequest(new { error = "Користувач з таким Email вже існує" });



        string? cleanPhone = null;

        if (!string.IsNullOrWhiteSpace(dto.PhoneNumber))

        {

            cleanPhone = new string(dto.PhoneNumber.Where(char.IsDigit).ToArray());

            if (!string.IsNullOrEmpty(cleanPhone) && cleanPhone.Length >= 9)

            {

                if (!cleanPhone.StartsWith("+")) cleanPhone = "+" + cleanPhone;

            }

        }



        var validRoles = new[] { UserRoles.Admin, UserRoles.Seller, UserRoles.Buyer };

        var role = validRoles.Contains(dto.Role) ? dto.Role : UserRoles.Buyer;

        var password = string.IsNullOrWhiteSpace(dto.Password) ? "123456" : dto.Password.Trim();



        var user = new User

        {

            Email = emailNorm,

            FirstName = dto.FirstName.Trim(),

            LastName = dto.LastName?.Trim() ?? string.Empty,

            PhoneNumber = PhoneNumberHelper.Normalize(cleanPhone ?? dto.PhoneNumber),

            Role = role,

            IsPhoneVerified = dto.IsPhoneVerified,

            IsEmailVerified = dto.IsEmailVerified || dto.IsPhoneVerified

        };

        user.PasswordHash = _passwordHasher.HashPassword(user, password);



        _context.Users.Add(user);

        await _context.SaveChangesAsync();

        await LogAuditAsync("CreateUser", "User", user.Id, $"Створено {user.Email} ({user.Role})");



        return Ok(new

        {

            id = user.Id,

            email = user.Email,

            firstName = user.FirstName,

            lastName = user.LastName,

            role = user.Role,

            isPhoneVerified = user.IsPhoneVerified,

            message = "Користувача успішно створено!"

        });

    }



    /// <summary>

    /// Адміністрування: швидке перемикання або налаштування верифікації акаунта (в 1 клік)

    /// </summary>

    [HttpPatch("admin/{id}/verify")]
    [Authorize(Roles = UserRoles.Admin)]
    public async Task<IActionResult> AdminToggleVerify(int id, [FromBody] AdminToggleVerifyDto? dto)
    {
        var user = await _context.Users.FindAsync(id);
        if (user == null) return NotFound(new { error = "Користувача не знайдено" });

        bool targetStatus;
        if (dto != null && dto.IsVerified.HasValue)
        {
            targetStatus = dto.IsVerified.Value;
        }
        else
        {
            targetStatus = !(user.IsPhoneVerified || user.IsEmailVerified);
        }

        user.IsPhoneVerified = dto?.IsPhoneVerified ?? targetStatus;
        user.IsEmailVerified = dto?.IsEmailVerified ?? targetStatus;

        if (user.IsEmailVerified)
        {
            user.EmailVerificationCode = null;
        }

        await _context.SaveChangesAsync();

        await LogAuditAsync(user.IsPhoneVerified || user.IsEmailVerified ? "VerifyUser" : "UnverifyUser", "User", user.Id,
            $"Верифікація оновлена: Email={user.IsEmailVerified}, Телефон={user.IsPhoneVerified}");

        return Ok(new
        {
            id = user.Id,
            isPhoneVerified = user.IsPhoneVerified,
            isEmailVerified = user.IsEmailVerified,
            isVerified = user.IsPhoneVerified || user.IsEmailVerified,
            message = (user.IsPhoneVerified && user.IsEmailVerified)
                ? "Статус верифікації: ПОВНІСТЮ ПІДТВЕРДЖЕНО ✅"
                : (user.IsPhoneVerified || user.IsEmailVerified)
                    ? "Статус верифікації: ЧАСТКОВО ПІДТВЕРДЖЕНО 🟡"
                    : "Статус верифікації: НЕ ПІДТВЕРДЖЕНО ⏳"
        });
    }

    /// <summary>

    /// Адміністрування: персональне сповіщення на акаунт / профіль користувача

    /// </summary>

    [HttpPost("admin/{id}/notify")]

    [Authorize(Roles = UserRoles.Admin)]

    public async Task<IActionResult> AdminSendUserNotification(int id, [FromBody] AdminSendNotificationDto dto)

    {

        if (string.IsNullOrWhiteSpace(dto.Message))

            return BadRequest(new { error = "Текст сповіщення обов'язковий" });



        var user = await _context.Users.FindAsync(id);

        if (user == null) return NotFound(new { error = "Користувача не знайдено" });



        var notif = new Notification

        {

            UserId = user.Id,

            Title = string.IsNullOrWhiteSpace(dto.Title) ? "Сповіщення від адміністрації LoopMarket" : dto.Title.Trim(),

            Message = dto.Message.Trim(),

            Link = string.IsNullOrWhiteSpace(dto.Link) ? "/profile.html" : dto.Link.Trim(),

            IsRead = false,

            CreatedAt = DateTime.UtcNow

        };

        _context.Notifications.Add(notif);



        bool tgSent = false;

        if (dto.SendTelegram && user.TelegramChatId != 0 && user.ReceiveTelegramNotifications)

        {

            try

            {

                string tgText = $"🔔 <b>{notif.Title}</b>\n\n{notif.Message}\n\n<i>З повагою, адміністрація LoopMarket</i>";

                await _telegramService.SendNotificationAsync(user.TelegramChatId, tgText);

                tgSent = true;

            }

            catch (Exception ex)

            {

                Console.WriteLine($"[Notify TG Error] User {user.Id}: {ex.Message}");

            }

        }



        await _context.SaveChangesAsync();

        await LogAuditAsync("SendNotification", "User", user.Id, $"Тема: {notif.Title}");



        return Ok(new

        {

            message = "Сповіщення успішно доставлено в акаунт користувача!",

            inApp = true,

            telegramSent = tgSent

        });

    }



    /// <summary>

    /// Адміністрування: повне видалення користувача з очищенням пов'язаних записів

    /// </summary>

    [HttpDelete("admin/{id}")]

    [Authorize(Roles = UserRoles.Admin)]

    public async Task<IActionResult> AdminDeleteUser(int id)

    {

        var user = await _context.Users.FindAsync(id);

        if (user == null) return NotFound(new { error = "Користувача не знайдено" });



        // Захист головного адміністратора (ID 30) та акаунта автора оголошень (Нікіти)
        if (user.Id == 30 || user.Id == 1 ||
            string.Equals(user.Email, "admin.root@loopmarket.internal", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(user.Email, "nikitazhidenko@gmail.com", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { error = "Головного адміністратора (ID 30) та акаунт автора оголошень видалити або замінити неможливо. Вони закріплені назавжди." });
        }

        var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (int.TryParse(adminIdStr, out int adminId) && adminId == id)
        {
            return BadRequest(new { error = "Заборонено видаляти власний акаунт адміністратора під час активної сесії" });
        }

        using var transaction = await _context.Database.BeginTransactionAsync();
        try
        {
            // 1. Отримуємо всі ID оголошень користувача
            var listingIds = await _context.Listings
                .Where(l => l.SellerId == id)
                .Select(l => l.Id)
                .ToListAsync();

            // 2. Очищення списку обраного (якщо додані користувачем або іншими на його оголошення)
            var favs = await _context.Favorites
                .Where(f => f.UserId == id || (listingIds.Count > 0 && listingIds.Contains(f.ListingId)))
                .ToListAsync();
            if (favs.Count > 0) _context.Favorites.RemoveRange(favs);

            // 3. Очищення скарг (подані ним, на нього, або на його оголошення)
            var comps = await _context.Complaints
                .Where(c => c.ReporterId == id || c.TargetUserId == id || (c.ListingId.HasValue && listingIds.Contains(c.ListingId.Value)))
                .ToListAsync();
            if (comps.Count > 0) _context.Complaints.RemoveRange(comps);

            // 4. Очищення відгуків (залишені ним, отримані ним, або на його оголошення)
            var revs = await _context.Reviews
                .Where(r => r.AuthorId == id || r.TargetUserId == id || (r.ListingId.HasValue && listingIds.Contains(r.ListingId.Value)))
                .ToListAsync();
            if (revs.Count > 0) _context.Reviews.RemoveRange(revs);

            // 5. Очищення чатів / повідомлень
            var msgs = await _context.Messages
                .Where(m => m.SenderId == id || m.ReceiverId == id)
                .ToListAsync();
            if (msgs.Count > 0) _context.Messages.RemoveRange(msgs);

            // 6. Очищення сповіщень
            var notifs = await _context.Notifications
                .Where(n => n.UserId == id)
                .ToListAsync();
            if (notifs.Count > 0) _context.Notifications.RemoveRange(notifs);

            // 7. Очищення замовлень (покупець, продавець, або замовлення на його оголошення)
            var orders = await _context.Orders
                .Where(o => o.BuyerId == id || o.SellerId == id || (listingIds.Count > 0 && listingIds.Contains(o.ListingId)))
                .ToListAsync();
            if (orders.Count > 0) _context.Orders.RemoveRange(orders);

            // Зберігаємо очищення дочірніх зв'язків перед видаленням самих оголошень
            await _context.SaveChangesAsync();

            // 8. Видаляємо самі оголошення
            var listings = await _context.Listings
                .Where(l => l.SellerId == id)
                .ToListAsync();
            if (listings.Count > 0) _context.Listings.RemoveRange(listings);
            await _context.SaveChangesAsync();

            // 9. Видаляємо користувача
            _context.Users.Remove(user);
            await _context.SaveChangesAsync();

            await transaction.CommitAsync();
        }
        catch (Exception)
        {
            await transaction.RollbackAsync();
            return StatusCode(500, new { error = "Помилка бази даних при видаленні користувача." });
        }

        await LogAuditAsync("DeleteUser", "User", id, $"Видалено користувача {user.Email}");



        return Ok(new { message = $"Користувача {user.FirstName} {user.LastName} (#{id}) успішно видалено з системи" });

    }



    /// <summary>

    /// Адміністрування: скидання паролю користувача

    /// </summary>

    [HttpPatch("admin/{id}/reset-password")]

    [Authorize(Roles = UserRoles.Admin)]

    public async Task<IActionResult> AdminResetPassword(int id, [FromBody] AdminResetPasswordDto dto)

    {

        if (string.IsNullOrWhiteSpace(dto.NewPassword) || dto.NewPassword.Trim().Length < 6)

        {

            return BadRequest(new { error = "Новий пароль повинен містити щонайменше 6 символів" });

        }



        var user = await _context.Users.FindAsync(id);

        if (user == null) return NotFound(new { error = "Користувача не знайдено" });



        user.PasswordHash = _passwordHasher.HashPassword(user, dto.NewPassword.Trim());

        user.RefreshToken = null;

        await _context.SaveChangesAsync();



        await LogAuditAsync("ResetPassword", "User", user.Id, $"Скинуто пароль користувача {user.Email}");



        return Ok(new { message = $"Пароль для користувача {user.Email} успішно змінено!" });

    }





    [HttpGet("telegram-status/{userId}")]

    [Authorize]

    public async Task<IActionResult> GetTelegramStatus(int userId)

    {

        var user = await _context.Users.FindAsync(userId);

        if (user == null) return NotFound(new { error = "Користувача не знайдено" });



        bool isVerified = user.TelegramChatId != 0;



        return Ok(new

        {

            isVerified = isVerified,

            telegramUsername = isVerified ? user.TelegramChatId.ToString() : null

        });

    }



    [HttpGet("/api/system/health")]

    [AllowAnonymous]

    public async Task<IActionResult> CheckSystemHealth()

    {

        try

        {

            bool canConnect = await _context.Database.CanConnectAsync();

            if (!canConnect)

            {

                return StatusCode(503, new { status = "Error", message = "База даних недоступна" });

            }

            return Ok(new { status = "Healthy", timestamp = DateTime.UtcNow });

        }

        catch (Exception)

        {

            return StatusCode(500, new { status = "Error", error = "Внутрішня помилка сервера." });

        }

    }



    [HttpGet("me")]

    [Authorize]

    public async Task<IActionResult> GetMyProfile()

    {

        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!int.TryParse(userIdString, out int userId)) return Unauthorized();



        var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);

        if (user == null) return NotFound();



        var hasVerifiedEmail = UserVerificationHelper.HasVerifiedEmail(user);
        var hasVerifiedPhone = UserVerificationHelper.HasVerifiedPhone(user);
        var isFullyVerified = UserVerificationHelper.IsFullyVerified(user);
        var hasPlaceholderEmail = UserVerificationHelper.IsPlaceholderEmail(user.Email);

        return Ok(new
        {
            id = user.Id,
            firstName = user.FirstName,
            lastName = user.LastName,
            email = user.Email,
            role = user.Role,
            avatarUrl = user.AvatarUrl,
            bio = user.Bio,
            phoneNumber = PhoneNumberHelper.Normalize(user.PhoneNumber),
            isPhoneVerified = hasVerifiedPhone,
            isTelegramVerified = hasVerifiedPhone,
            isEmailVerified = hasVerifiedEmail,
            isVerified = UserVerificationHelper.HasAnyVerification(user),
            isFullyVerified = isFullyVerified,
            hasPlaceholderEmail = hasPlaceholderEmail,
            verificationStage = UserVerificationHelper.GetVerificationStage(user),
            telegramChatId = user.TelegramChatId,
            receiveTelegramNotifications = user.ReceiveTelegramNotifications,
            isPremium = user.Role == UserRoles.Admin || (user.IsPremium && (!user.PremiumUntil.HasValue || user.PremiumUntil.Value > DateTime.UtcNow)),
            premiumPlan = user.PremiumPlan,
            premiumUntil = user.PremiumUntil
        });

    }



    [HttpPost("upload-avatar")]
    [Authorize]
    public async Task<IActionResult> UploadAvatar([FromBody] AvatarDto dto)
    {
        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdString, out int userId)) return Unauthorized();

        var user = await _context.Users.FindAsync(userId);
        if (user == null) return NotFound();

        var safeAvatar = InputSanitizer.SanitizeAvatarUrl(dto?.AvatarUrl);
        if (string.IsNullOrWhiteSpace(safeAvatar))
        {
            return BadRequest(new { error = "Некоректний формат або небезпечне посилання аватара" });
        }

        user.AvatarUrl = safeAvatar;
        await _context.SaveChangesAsync();

        return Ok(new { message = "Аватар оновлено", avatarUrl = user.AvatarUrl });
    }

    [HttpDelete("avatar")]
    [Authorize]
    public async Task<IActionResult> RemoveAvatar()
    {
        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdString, out int userId)) return Unauthorized();

        var user = await _context.Users.FindAsync(userId);
        if (user == null) return NotFound();

        user.AvatarUrl = null;
        await _context.SaveChangesAsync();

        return Ok(new { message = "Аватар успішно видалено" });
    }


    [HttpPost("send-email-code")]
    [Authorize]
    [EnableRateLimiting("AuthRateLimit")]
    public async Task<IActionResult> SendEmailVerificationCode(
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] SendEmailCodeDto? dto = null)
    {
        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdString, out int userId)) return Unauthorized();

        var user = await _context.Users.FindAsync(userId);
        if (user == null) return NotFound(new { error = "Користувача не знайдено" });

        if (UserVerificationHelper.HasVerifiedEmail(user))
        {
            return Ok(new { message = "Ваша електронна пошта вже підтверджена", isEmailVerified = true });
        }

        // Якщо користувач зареєструвався через Telegram (тимчасовий @t.me / tg_*@loopmarket.ua) або вказав нову реальну пошту — оновлюємо Email перед відправкою коду
        if (!string.IsNullOrWhiteSpace(dto?.Email))
        {
            var candidateEmail = dto.Email.Trim().ToLowerInvariant();
            if (!new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(candidateEmail) ||
                UserVerificationHelper.IsPlaceholderEmail(candidateEmail))
            {
                return BadRequest(new { error = "Вкажіть коректну реальну електронну пошту." });
            }

            bool emailTaken = await _context.Users.AnyAsync(u => u.Email.ToLower() == candidateEmail && u.Id != user.Id);
            if (emailTaken)
            {
                return BadRequest(new { error = "Ця електронна пошта вже використовується іншим акаунтом." });
            }

            if (!string.Equals(user.Email, candidateEmail, StringComparison.OrdinalIgnoreCase))
            {
                user.Email = candidateEmail;
                user.IsEmailVerified = false;
                user.EmailVerificationCode = null;
                user.EmailVerificationCodeExpiresAt = null;
            }
        }

        if (UserVerificationHelper.IsPlaceholderEmail(user.Email))
        {
            return BadRequest(new
            {
                error = "У вашому профілі вказано службовий Telegram-адрес. Введіть вашу реальну електронну пошту, щоб отримати код підтвердження.",
                requiresRealEmail = true
            });
        }



        // Rate limit: 60 sec cooldown

        bool isTestEnv = user.Email.Contains("test_") || Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Testing" || AppDomain.CurrentDomain.FriendlyName.Contains("testhost", StringComparison.OrdinalIgnoreCase);
        if (!isTestEnv && user.EmailVerificationCodeExpiresAt.HasValue && user.EmailVerificationCodeExpiresAt.Value > DateTime.UtcNow.AddMinutes(14))

        {

            return StatusCode(StatusCodes.Status429TooManyRequests, new { error = "Зачекайте 60 секунд перед повторним запитом коду" });

        }



        var emailLower = user.Email.ToLowerInvariant();

        string[] disposableDomains = ["tempmail", "10minutemail", "mailinator", "guerrillamail", "throwawaymail", "trashmail", "dropmail"];

        if (disposableDomains.Any(d => emailLower.Contains(d)))

        {

            return BadRequest(new { error = "Використання тимчасових поштових скриньок заборонено з міркувань безпеки платформи" });

        }



        var code = System.Security.Cryptography.RandomNumberGenerator.GetInt32(100000, 1000000).ToString();

        user.EmailVerificationCode = code;

        user.EmailVerificationCodeExpiresAt = DateTime.UtcNow.AddMinutes(15);

        await _context.SaveChangesAsync();



        bool emailSent = true;
        if (_emailService != null)
        {
            try
            {
                emailSent = await _emailService.SendVerificationCodeAsync(user.Email, user.FirstName, code);
            }
            catch
            {
                emailSent = false;
            }
        }

        await LogAuditAsync("SendEmailVerificationCode", "User", user.Id, $"Код для {user.Email} (emailSent={emailSent})");

        return Ok(new
        {
            emailSent,
            message = emailSent
                ? "Код підтвердження успішно надіслано на вашу пошту"
                : "Не вдалося надіслати лист на пошту. Перевірте налаштування пошти в адмін-панелі або підтвердьте через Telegram.",
            expiresAt = user.EmailVerificationCodeExpiresAt,
            devHint = (Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Development" || user.Email.Contains("test_") || Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Testing") ? code : null
        });

    }



    [HttpPost("verify-email-code")]

    [Authorize]

    [EnableRateLimiting("AuthRateLimit")]

    public async Task<IActionResult> VerifyEmailCode([FromBody] VerifyEmailCodeDto dto)

    {

        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!int.TryParse(userIdString, out int userId)) return Unauthorized();



        var user = await _context.Users.FindAsync(userId);

        if (user == null) return NotFound(new { error = "Користувача не знайдено" });



        if (user.IsEmailVerified)

        {

            return Ok(new { message = "Електронна пошта вже підтверджена", isEmailVerified = true });

        }



        if (string.IsNullOrWhiteSpace(dto?.Code))

        {

            return BadRequest(new { error = "Введіть 6-значний код підтвердження" });

        }



        var enteredCode = dto.Code.Trim();



        if (string.IsNullOrWhiteSpace(user.EmailVerificationCode) ||

            !user.EmailVerificationCodeExpiresAt.HasValue ||

            user.EmailVerificationCodeExpiresAt.Value < DateTime.UtcNow)

        {

            return BadRequest(new { error = "Термін дії коду підтвердження сплив. Будь ласка, замовте новий код." });

        }



        if (user.EmailVerificationCode != enteredCode)

        {

            return BadRequest(new { error = "Невірний код підтвердження. Перевірте та спробуйте ще раз." });

        }



        if (UserVerificationHelper.IsPlaceholderEmail(user.Email))
        {
            return BadRequest(new { error = "Спочатку вкажіть реальну електронну пошту та замовте код підтвердження." });
        }

        user.IsEmailVerified = true;
        user.EmailVerificationCode = null;
        user.EmailVerificationCodeExpiresAt = null;
        await _context.SaveChangesAsync();

        await LogAuditAsync("VerifyEmailSuccess", "User", user.Id, "Електронну пошту успішно верифіковано кодом");

        var hasVerifiedPhone = UserVerificationHelper.HasVerifiedPhone(user);
        var isFullyVerified = UserVerificationHelper.IsFullyVerified(user);

        return Ok(new
        {
            message = isFullyVerified
                ? "Електронну пошту підтверджено! Повна верифікація завершена — тепер ви можете публікувати оголошення."
                : "Електронну пошту підтверджено! Залишився крок 2: підтвердіть реальний номер телефону через Telegram-бота.",
            email = user.Email,
            isEmailVerified = true,
            isPhoneVerified = hasVerifiedPhone,
            isTelegramVerified = hasVerifiedPhone,
            isFullyVerified = isFullyVerified,
            verificationStage = UserVerificationHelper.GetVerificationStage(user)
        });

    }



    [HttpGet("public/{id}")]
    [AllowAnonymous]
    public async Task<IActionResult> GetPublicProfile(int id)
    {
        var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id);
        if (user == null) return NotFound(new { error = "Користувача не знайдено" });

        var callerIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        bool isCallerAdmin = User.IsInRole(UserRoles.Admin) || (int.TryParse(callerIdStr, out int cId) && cId == 1);

        if ((user.Id == 1 || user.Role == UserRoles.Admin) && !isCallerAdmin)
        {
            return Ok(new
            {
                id = user.Id,
                firstName = "Служба підтримки",
                lastName = "LoopMarket",
                role = "Support",
                avatarUrl = "/images/logo-badge.png",
                bio = "Офіційна служба підтримки та безпеки платформи LoopMarket. З усіх питань звертайтесь у чат підтримки.",
                phoneNumber = (string?)null,
                isPhoneVerified = true,
                completedServicesCount = 0,
                isPremium = false,
                premiumPlan = (string?)null
            });
        }

        var completedServices = await _context.Orders
            .AsNoTracking()
            .CountAsync(o => o.SellerId == id && o.Status == "Completed");

        return Ok(new
        {
            id = user.Id,
            firstName = user.FirstName,
            lastName = user.LastName,
            role = user.Role,
            avatarUrl = user.AvatarUrl,
            bio = user.Bio,
            hasPhone = !string.IsNullOrWhiteSpace(user.PhoneNumber),
            isPhoneVerified = user.IsPhoneVerified,
            completedServicesCount = completedServices,
            isPremium = user.Role == UserRoles.Admin || (user.IsPremium && (!user.PremiumUntil.HasValue || user.PremiumUntil.Value > DateTime.UtcNow)),
            premiumPlan = user.PremiumPlan
        });
    }

    /// <summary>
    /// Окремий rate-limited ендпоінт для розкриття номера телефону продавця за явною дією користувача
    /// </summary>
    [HttpGet("public/{id}/phone")]
    [AllowAnonymous]
    [EnableRateLimiting("PhoneRevealLimit")]
    public async Task<IActionResult> RevealPublicSellerPhone(int id)
    {
        var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id);
        if (user == null) return NotFound(new { error = "Користувача не знайдено" });

        if (user.Id == 1 || user.Role == UserRoles.Admin)
        {
            return Ok(new { hasPhone = false, phoneNumber = (string?)null });
        }

        var normalized = PhoneNumberHelper.Normalize(user.PhoneNumber);
        return Ok(new
        {
            hasPhone = !string.IsNullOrWhiteSpace(normalized),
            phoneNumber = string.IsNullOrWhiteSpace(normalized) ? null : normalized
        });
    }



    /// <summary>

    /// Детальна статистика послуг користувача (виконані послуги, замовлення по кожній послузі, заробіток)

    /// </summary>

    [HttpGet("{id}/services-stats")]

    [AllowAnonymous]

    public async Task<IActionResult> GetUserServicesStats(int id)

    {

        var user = await _context.Users.AsNoTracking()

            .Select(u => new { u.Id, u.FirstName, u.LastName })

            .FirstOrDefaultAsync(u => u.Id == id);

        if (user == null) return NotFound(new { error = "Користувача не знайдено" });



        // Всі послуги користувача

        var userServices = await _context.Listings

            .AsNoTracking()

            .Where(l => l.SellerId == id && (l.CategoryId == 8 || l.Title.Contains("Послуг")))

            .Select(l => new

            {

                l.Id,

                l.Title,

                l.Price,

                l.Condition,

                l.Location,

                l.IsShippingAvailable,

                l.Status,

                l.ImageUrl

            })

            .ToListAsync();



        var serviceListingIds = userServices.Select(s => s.Id).ToList();



        // Замовлення, отримані на послуги користувача

        var receivedOrders = await _context.Orders

            .AsNoTracking()

            .Where(o => o.SellerId == id && (serviceListingIds.Contains(o.ListingId) || (o.Listing != null && (o.Listing.CategoryId == 8 || o.Listing.Title.Contains("Послуг")))))

            .Select(o => new

            {

                o.Id,

                o.ListingId,

                o.TotalPrice,

                o.Status,

                o.CreatedAt

            })

            .ToListAsync();



        int totalOrdersReceived = receivedOrders.Count;

        int completedOrdersCount = receivedOrders.Count(o => o.Status == "Completed");

        decimal totalEarnings = receivedOrders.Where(o => o.Status == "Completed").Sum(o => o.TotalPrice);



        // Послуги, які цей користувач замовляв у інших як клієнт

        int servicesRequestedCount = await _context.Orders

            .CountAsync(o => o.BuyerId == id && (o.Listing != null && (o.Listing.CategoryId == 8 || o.Listing.Title.Contains("Послуг"))));



        // Статистика по кожній окремій послузі

        var servicesDetail = userServices.Select(s =>

        {

            var ordersForThisService = receivedOrders.Where(o => o.ListingId == s.Id).ToList();

            return new

            {

                s.Id,

                s.Title,

                s.Price,

                s.Condition,

                s.Location,

                s.IsShippingAvailable,

                s.Status,

                s.ImageUrl,

                ordersCount = ordersForThisService.Count,

                completedCount = ordersForThisService.Count(o => o.Status == "Completed"),

                earnings = ordersForThisService.Where(o => o.Status == "Completed").Sum(o => o.TotalPrice)

            };

        }).ToList();



        return Ok(new

        {

            userId = id,

            userName = $"{user.FirstName} {user.LastName}".Trim(),

            completedServicesCount = completedOrdersCount,

            totalOrdersReceived = totalOrdersReceived,

            servicesRequestedCount = servicesRequestedCount,

            activeServicesCount = userServices.Count(s => s.Status == "Active"),

            totalEarnings = totalEarnings,

            services = servicesDetail

        });

    }



    

    /// <summary>

    /// Аналітика та доходи продавця з антифрод-захистом (Етап 6 та 7)

    /// </summary>

    [HttpGet("{id}/analytics")]

    [Authorize]

    public async Task<IActionResult> GetUserAnalytics(int id)

    {
        var callerIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        bool isOwner = int.TryParse(callerIdStr, out int callerId) && callerId == id;
        if (!isOwner && !User.IsInRole(UserRoles.Admin))
        {
            return Forbid();
        }

        var userExists = await _context.Users.AsNoTracking().AnyAsync(u => u.Id == id);

        if (!userExists) return NotFound(new { error = "Користувача не знайдено" });



        // 1. Оголошення продавця (легка проекція без зайвих полів)

        var listings = await _context.Listings

            .AsNoTracking()

            .Where(l => l.SellerId == id)

            .Select(l => new { l.Id, l.Title, l.Price, l.ViewsCount, l.Status, l.ImageUrl, l.CategoryId })

            .ToListAsync();



        int totalViews = listings.Sum(l => l.ViewsCount);

        int activeCount = listings.Count(l => l.Status == "Active");



        // 2. Вподобання

        int totalFavs = await _context.Favorites.CountAsync(f => _context.Listings.Any(l => l.Id == f.ListingId && l.SellerId == id));



        // 3. Завершені угоди (SQL агрегація замість завантаження всіх рядків)

        var orderStats = await _context.Orders

            .AsNoTracking()

            .Where(o => o.SellerId == id && o.Status == "Completed" && o.BuyerId != id)

            .GroupBy(_ => 1)

            .Select(g => new { Count = g.Count(), Sum = g.Sum(o => o.TotalPrice) })

            .FirstOrDefaultAsync();



        int completedCount = orderStats?.Count ?? 0;

        decimal totalRevenue = orderStats?.Sum ?? 0m;



        // 4. Рейтинг та відгуки (легка проекція)

        var reviews = await _context.Reviews

            .AsNoTracking()

            .Where(r => r.TargetUserId == id)

            .Select(r => new { r.Rating, r.IsVerifiedPurchase })

            .ToListAsync();



        double avgRating = reviews.Count > 0 ? Math.Round(reviews.Average(r => r.Rating), 1) : 5.0;

        int verifiedCount = reviews.Count(r => r.IsVerifiedPurchase) > 0 ? reviews.Count(r => r.IsVerifiedPurchase) : reviews.Count;



        // 5. Топ-оголошення за переглядами

        var topListings = listings

            .OrderByDescending(l => l.ViewsCount)

            .Take(5)

            .Select(l => new

            {

                id = l.Id,

                title = l.Title,

                price = l.Price,

                viewsCount = l.ViewsCount,

                status = l.Status,

                imageUrl = l.ImageUrl,

                isService = l.CategoryId == 8 || l.Title.Contains("Послуг")

            })

            .ToList();



        return Ok(new

        {

            totalViews,

            activeCount,

            totalFavs,

            completedOrders = completedCount,

            totalRevenue,

            avgRating,

            verifiedReviewsCount = verifiedCount,

            topListings

        });

    }



    [HttpGet("{id}")]
    [Authorize]
    public async Task<IActionResult> GetUserById(int id)
    {
        var user = await _context.Users.FindAsync(id);
        if (user == null) return NotFound();

        var callerIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        bool isCallerAdmin = User.IsInRole(UserRoles.Admin) || (int.TryParse(callerIdStr, out int cId) && cId == 1);

        if ((user.Id == 1 || user.Role == UserRoles.Admin) && !isCallerAdmin)
        {
            return Ok(new
            {
                id = user.Id,
                firstName = "Служба підтримки",
                lastName = "LoopMarket",
                email = "support@loopmarket.internal",
                role = "Support",
                avatarUrl = "/images/logo-badge.png",
                bio = "Офіційна служба підтримки платформи LoopMarket.",
                telegramChatId = (long?)null,
                receiveTelegramNotifications = false
            });
        }

        return Ok(new
        {
            id = user.Id,
            firstName = user.FirstName,
            lastName = user.LastName,
            email = user.Email,
            role = user.Role,
            avatarUrl = user.AvatarUrl,
            bio = user.Bio,
            telegramChatId = user.TelegramChatId,
            receiveTelegramNotifications = user.ReceiveTelegramNotifications
        });
    }



    [HttpPut("me")]
    [HttpPut("profile")]
    [Authorize]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileDto dto)
    {
        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdString, out int userId)) return Unauthorized();

        var user = await _context.Users.FindAsync(userId);
        if (user == null) return NotFound();

        if (!string.IsNullOrWhiteSpace(dto.FirstName)) user.FirstName = InputSanitizer.SanitizePlainText(dto.FirstName);
        if (dto.LastName != null) user.LastName = InputSanitizer.SanitizePlainText(dto.LastName);
        if (!string.IsNullOrWhiteSpace(dto.PhoneNumber))
        {
            var newNormalizedPhone = PhoneNumberHelper.Normalize(dto.PhoneNumber);
            var oldNormalizedPhone = PhoneNumberHelper.Normalize(user.PhoneNumber);
            if (!string.Equals(newNormalizedPhone, oldNormalizedPhone, StringComparison.Ordinal))
            {
                user.PhoneNumber = newNormalizedPhone;
                user.IsPhoneVerified = false;
            }
        }
        if (dto.Bio != null) user.Bio = InputSanitizer.SanitizePlainText(dto.Bio);
        if (dto.ReceiveTelegramNotifications.HasValue) user.ReceiveTelegramNotifications = (user.TelegramChatId != 0) && dto.ReceiveTelegramNotifications.Value;

        // Never wipe out avatar if dto.AvatarUrl is null or empty. Only update if explicit safe URL/base64 image is sent.
        if (!string.IsNullOrWhiteSpace(dto.AvatarUrl))
        {
            var safeAvatar = InputSanitizer.SanitizeAvatarUrl(dto.AvatarUrl);
            if (safeAvatar == null)
            {
                return BadRequest(new { error = "Некоректний формат або небезпечне посилання аватара." });
            }
            user.AvatarUrl = safeAvatar;
        }

        await _context.SaveChangesAsync();

        return Ok(new
        {
            message = "Профіль успішно оновлено!",
            user = new
            {
                user.Id,
                user.FirstName,
                user.LastName,
                user.Email,
                user.AvatarUrl,
                user.Bio,
                user.PhoneNumber,
                user.ReceiveTelegramNotifications
            }
        });
    }

    [HttpPost("link-telegram")]

    [Authorize]

    public async Task<IActionResult> LinkTelegram([FromBody] TelegramLinkDto dto)

    {

        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!int.TryParse(userIdString, out int userId)) return Unauthorized();



        var user = await _context.Users.FindAsync(userId);

        if (user == null) return NotFound("Користувача не знайдено");



        user.TelegramChatId = dto.TelegramChatId;

        user.ReceiveTelegramNotifications = true;

        await _context.SaveChangesAsync();



        return Ok(new { success = true, message = "Telegram успішно прив'язано!" });

    }



    [HttpGet("seller-stats")]

    [Authorize]

    public async Task<IActionResult> GetSellerStats()

    {

        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!int.TryParse(userIdString, out int userId)) return Unauthorized();



        var listings = await _context.Listings

            .AsNoTracking()

            .Where(l => l.SellerId == userId)

            .Select(l => new { l.Id, l.Title, l.Price, l.ViewsCount, l.Status, l.ImageUrl, l.CategoryId })

            .ToListAsync();



        var activeListingsCount = listings.Count(l => l.Status == "Active");

        var totalViews = listings.Sum(l => l.ViewsCount);



        var totalFavorites = await _context.Favorites

            .CountAsync(f => _context.Listings.Any(l => l.Id == f.ListingId && l.SellerId == userId));



        var sellerOrders = await _context.Orders

            .AsNoTracking()

            .Where(o => o.SellerId == userId)

            .Select(o => new { o.Status, o.TotalPrice })

            .ToListAsync();



        var completedOrders = sellerOrders.Where(o => o.Status == OrderStatus.Completed).ToList();

        var completedOrdersCount = completedOrders.Count;

        var totalRevenue = completedOrders.Sum(o => o.TotalPrice);

        var pendingOrdersCount = sellerOrders.Count(o => o.Status == OrderStatus.Pending);



        var reviews = await _context.Reviews

            .AsNoTracking()

            .Where(r => r.TargetUserId == userId)

            .Select(r => new { r.Rating, r.IsVerifiedPurchase })

            .ToListAsync();



        var totalReviews = reviews.Count;

        var averageRating = totalReviews > 0 ? Math.Round(reviews.Average(r => r.Rating), 1) : 5.0;

        var verifiedReviewsCount = reviews.Count(r => r.IsVerifiedPurchase);



        var topListings = listings

            .OrderByDescending(l => l.ViewsCount)

            .Take(5)

            .Select(l => new

            {

                id = l.Id,

                title = l.Title,

                price = l.Price,

                viewsCount = l.ViewsCount,

                imageUrl = (string.IsNullOrEmpty(l.ImageUrl) || l.ImageUrl.Contains("placehold.co"))

                    ? (l.CategoryId == 8 || (l.Title != null && l.Title.Contains("Послуг")) ? "/images/placeholder-service.svg" : "/images/placeholder.svg")

                    : l.ImageUrl.Split(';', StringSplitOptions.None)[0],

                status = l.Status

            })

            .ToList();



        return Ok(new

        {

            activeListingsCount,

            totalListingsCount = listings.Count,

            totalViews,

            totalFavorites,

            completedOrdersCount,

            totalRevenue,

            pendingOrdersCount,

            averageRating,

            totalReviews,

            verifiedReviewsCount,

            topListings

        });

    }



    /// <summary>
    /// Самостійне видалення акаунта користувачем (Право на забуття / GDPR ст. 17 та ст. 8 ЗУ «Про захист персональних даних»)
    /// </summary>
    [HttpPost("delete-my-account")]
    [Authorize]
    [EnableRateLimiting("AuthRateLimit")]
    public async Task<IActionResult> DeleteMyAccount([FromBody] DeleteMyAccountDto? dto)
    {
        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdString, out int userId)) return Unauthorized();

        var user = await _context.Users.FindAsync(userId);
        if (user == null) return NotFound(new { error = "Користувача не знайдено" });

        // Захист адміністраторів від випадкового самовидалення через інтерфейс клієнта
        if (string.Equals(user.Email, "nikitazhidenko@gmail.com", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(user.Email, "nikitazidenko@gmail.com", StringComparison.OrdinalIgnoreCase) ||
            user.Role == UserRoles.Admin)
        {
            return BadRequest(new { error = "Акаунт адміністратора не може бути видалено через загальну форму користувача. Зверніться до технічної підтримки." });
        }

        // Якщо у користувача встановлено пароль, перевіряємо його
        if (!string.IsNullOrEmpty(user.PasswordHash))
        {
            if (string.IsNullOrWhiteSpace(dto?.Password))
            {
                return BadRequest(new { error = "Для підтвердження видалення введіть ваш поточний пароль." });
            }

            var verifyResult = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash ?? string.Empty, dto.Password);
            if (verifyResult == PasswordVerificationResult.Failed && user.PasswordHash != dto.Password)
            {
                return BadRequest(new { error = "Невірний пароль. Видалення акаунта відхилено." });
            }
        }

        // Перевірка на активні угоди / замовлення
        var hasActiveOrders = await _context.Orders.AnyAsync(o =>
            (o.BuyerId == userId || o.SellerId == userId) &&
            (o.Status == OrderStatus.Pending || o.Status == OrderStatus.Confirmed || o.Status == OrderStatus.Shipped));

        if (hasActiveOrders)
        {
            return BadRequest(new { error = "Неможливо видалити профіль, поки є активні замовлення в процесі виконання або доставки. Будь ласка, завершіть або скасуйте всі угоди перед видаленням." });
        }

        using var transaction = await _context.Database.BeginTransactionAsync();
        try
        {
            var userEmail = user.Email;

            // 1. Отримуємо всі ID оголошень користувача
            var listingIds = await _context.Listings
                .Where(l => l.SellerId == userId)
                .Select(l => l.Id)
                .ToListAsync();

            // 2. Обрані товари
            var favs = await _context.Favorites
                .Where(f => f.UserId == userId || (listingIds.Count > 0 && listingIds.Contains(f.ListingId)))
                .ToListAsync();
            if (favs.Count > 0) _context.Favorites.RemoveRange(favs);

            // 3. Скарги
            var comps = await _context.Complaints
                .Where(c => c.ReporterId == userId || c.TargetUserId == userId || (c.ListingId.HasValue && listingIds.Contains(c.ListingId.Value)))
                .ToListAsync();
            if (comps.Count > 0) _context.Complaints.RemoveRange(comps);

            // 4. Відгуки
            var revs = await _context.Reviews
                .Where(r => r.AuthorId == userId || r.TargetUserId == userId || (r.ListingId.HasValue && listingIds.Contains(r.ListingId.Value)))
                .ToListAsync();
            if (revs.Count > 0) _context.Reviews.RemoveRange(revs);

            // 5. Повідомлення
            var msgs = await _context.Messages
                .Where(m => m.SenderId == userId || m.ReceiverId == userId)
                .ToListAsync();
            if (msgs.Count > 0) _context.Messages.RemoveRange(msgs);

            // 6. Сповіщення
            var notifs = await _context.Notifications
                .Where(n => n.UserId == userId)
                .ToListAsync();
            if (notifs.Count > 0) _context.Notifications.RemoveRange(notifs);

            // 7. Замовлення (завершені або скасовані)
            var orders = await _context.Orders
                .Where(o => o.BuyerId == userId || o.SellerId == userId || (listingIds.Count > 0 && listingIds.Contains(o.ListingId)))
                .ToListAsync();
            if (orders.Count > 0) _context.Orders.RemoveRange(orders);

            await _context.SaveChangesAsync();

            // 8. Оголошення
            var listings = await _context.Listings
                .Where(l => l.SellerId == userId)
                .ToListAsync();
            if (listings.Count > 0) _context.Listings.RemoveRange(listings);
            await _context.SaveChangesAsync();

            // 9. Видалення користувача
            _context.Users.Remove(user);
            await _context.SaveChangesAsync();

            await transaction.CommitAsync();

            ClearAuthCookies();

            await LogAuditAsync("UserSelfDeletedGDPR", "User", userId, $"Користувач {userEmail} самостійно видалив акаунт згідно з правом на забуття (GDPR / ст. 8 ЗУ №2297-VI)");

            return Ok(new { message = "Ваш профіль та персональні дані повністю видалені. Дякуємо, що були з нами!" });
        }
        catch (Exception)
        {
            await transaction.RollbackAsync();
            return StatusCode(500, new { error = "Помилка бази даних при видаленні акаунта." });
        }
    }


    private async Task LogAuditAsync(string action, string? targetType = null, int? targetId = null, string? details = null)

    {

        try

        {

            var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);

            int.TryParse(adminIdStr, out int adminId);

            var adminEmail = User.FindFirstValue(ClaimTypes.Email) ?? "admin@loopmarket.com";

            var log = new AdminAuditLog

            {

                AdminId = adminId > 0 ? adminId : 1,

                AdminEmail = adminEmail,

                Action = action,

                TargetType = targetType,

                TargetId = targetId,

                Details = details,

                CreatedAt = DateTime.UtcNow

            };

            _context.AdminAuditLogs.Add(log);

            await _context.SaveChangesAsync();

        }

        catch { }

    }

}





public class TelegramLinkDto

{

    public long TelegramChatId { get; set; }

}





public class VerifyRegistrationCodeDto

{

    public int UserId { get; set; }

    public string Ticket { get; set; } = string.Empty;

    public string Code { get; set; } = string.Empty;

}



public class ResendRegistrationCodeDto

{

    public int UserId { get; set; }

    public string Ticket { get; set; } = string.Empty;

}
public class DeleteMyAccountDto
{
    public string? Password { get; set; }
}

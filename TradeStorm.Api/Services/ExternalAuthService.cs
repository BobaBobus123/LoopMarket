using System;

using System.Collections.Generic;
using System.Security.Cryptography;
using System.Collections.Concurrent;

using System.Net.Http;

using System.Net.Http.Headers;

using System.Text.Json;

using System.Threading.Tasks;

using Microsoft.EntityFrameworkCore;

using Microsoft.Extensions.Configuration;

using TradeStorm.Api.Data;

using TradeStorm.Api.DTOs;

using TradeStorm.Api.Models;



namespace TradeStorm.Api.Services;



public class ExternalAuthService : IExternalAuthService
{
    private static readonly ConcurrentDictionary<string, (string RedirectUri, DateTime Expiry)> AuthorizationStates = new();

    private readonly AppDbContext _context;

    private readonly ITokenService _tokenService;

    private readonly IConfiguration _config;

    private readonly IHttpClientFactory _httpClientFactory;



    public ExternalAuthService(

        AppDbContext context,

        ITokenService tokenService,

        IConfiguration config,

        IHttpClientFactory httpClientFactory)

    {

        _context = context;

        _tokenService = tokenService;

        _config = config;

        _httpClientFactory = httpClientFactory;

    }



    public bool IsConfigured(string provider)

    {

        var clientId = GetClientId();

        return !string.IsNullOrWhiteSpace(clientId)

            && !clientId.Contains("demo", StringComparison.OrdinalIgnoreCase)

            && !clientId.Contains("placeholder", StringComparison.OrdinalIgnoreCase)

            && !clientId.Contains("your-google", StringComparison.OrdinalIgnoreCase);

    }



    private string GetClientId()

    {

        var envVal = Environment.GetEnvironmentVariable("GOOGLE_CLIENT_ID");

        if (!string.IsNullOrWhiteSpace(envVal)) return envVal;



        var cfgVal = _config["Authentication:Google:ClientId"];

        if (!string.IsNullOrWhiteSpace(cfgVal)

            && !cfgVal.Contains("YOUR_GOOGLE", StringComparison.OrdinalIgnoreCase)

            && !cfgVal.Contains("your-google", StringComparison.OrdinalIgnoreCase)

            && !cfgVal.Contains("placeholder", StringComparison.OrdinalIgnoreCase))

        {

            return cfgVal;

        }



        return "";

    }



    private string GetClientSecret()

    {

        var envVal = Environment.GetEnvironmentVariable("GOOGLE_CLIENT_SECRET");

        if (!string.IsNullOrWhiteSpace(envVal)) return envVal;



        var cfgVal = _config["Authentication:Google:ClientSecret"];

        if (!string.IsNullOrWhiteSpace(cfgVal)

            && !cfgVal.Contains("YOUR_GOOGLE", StringComparison.OrdinalIgnoreCase)

            && !cfgVal.Contains("your-google", StringComparison.OrdinalIgnoreCase))

        {

            return cfgVal;

        }



        return "";
    }

    private static bool IsAllowedRedirectUri(string? redirectUri)
    {
        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
            (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)))
        {
            return uri.AbsolutePath.Equals("/login.html", StringComparison.OrdinalIgnoreCase);
        }
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) return false;
        return uri.Host.Equals("loopmarket.in.ua", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.EndsWith(".loopmarket.in.ua", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.EndsWith(".onrender.com", StringComparison.OrdinalIgnoreCase);
    }



    public string GetAuthorizationUrl(string provider, string redirectUri)
    {
        var clientId = GetClientId();
        var scope = Uri.EscapeDataString("openid email profile");
        var encodedRedirect = Uri.EscapeDataString(redirectUri);
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        AuthorizationStates[state] = (redirectUri, DateTime.UtcNow.AddMinutes(10));

        return $"https://accounts.google.com/o/oauth2/v2/auth?client_id={clientId}&redirect_uri={encodedRedirect}&response_type=code&scope={scope}&access_type=offline&prompt=consent&state={state}";

    }



    public async Task<(bool Success, string? Error, User? User, string? AccessToken, string? RefreshToken)> AuthenticateExternalAsync(ExternalAuthDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.State) ||
            !AuthorizationStates.TryRemove(dto.State, out var authorizationState) ||
            authorizationState.Expiry <= DateTime.UtcNow)
        {
            return (false, "Недійсний або прострочений OAuth state", null, null, null);
        }

        var redirectUri = !string.IsNullOrWhiteSpace(dto.RedirectUri) ? dto.RedirectUri : authorizationState.RedirectUri;
        if (!IsAllowedRedirectUri(redirectUri) || !string.Equals(redirectUri, authorizationState.RedirectUri, StringComparison.Ordinal))
        {
            return (false, "Redirect URI не дозволено", null, null, null);
        }

        if (string.IsNullOrWhiteSpace(dto.Code))
        {
            return (false, "Код авторизації не надано", null, null, null);

        }



        // Якщо налаштовано реальний Google ClientId — виконуємо обмін коду через Google OAuth API

        if (IsConfigured("Google"))

        {

            try

            {

                var clientId = GetClientId();

                var clientSecret = GetClientSecret();

                var googleRedirectUri = redirectUri;



                var client = _httpClientFactory.CreateClient();



                // 1. Обмін authorization_code на access_token Google

                var tokenParams = new Dictionary<string, string>

                {

                    { "code", dto.Code },

                    { "client_id", clientId },

                    { "client_secret", clientSecret },

                    { "redirect_uri", googleRedirectUri },

                    { "grant_type", "authorization_code" }

                };



                var tokenResponse = await client.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(tokenParams));

                if (!tokenResponse.IsSuccessStatusCode)

                {

                    // Без шуму в консолі / логах

                    return (false, "Не вдалося підтвердити код через Google. Спробуйте ще раз.", null, null, null);

                }



                var tokenContent = await tokenResponse.Content.ReadAsStringAsync();

                using var tokenDoc = JsonDocument.Parse(tokenContent);

                var root = tokenDoc.RootElement;

                if (!root.TryGetProperty("access_token", out var accessTokenElem))

                {

                    return (false, "Google не надав access_token", null, null, null);

                }

                var googleAccessToken = accessTokenElem.GetString();



                // 2. Отримання профілю користувача через Google UserInfo

                var userInfoRequest = new HttpRequestMessage(HttpMethod.Get, "https://www.googleapis.com/oauth2/v3/userinfo");

                userInfoRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", googleAccessToken);



                var userInfoResponse = await client.SendAsync(userInfoRequest);

                if (!userInfoResponse.IsSuccessStatusCode)

                {

                    return (false, "Не вдалося отримати профіль користувача від Google", null, null, null);

                }



                var userInfoContent = await userInfoResponse.Content.ReadAsStringAsync();

                using var userDoc = JsonDocument.Parse(userInfoContent);

                var userRoot = userDoc.RootElement;



                var email = userRoot.TryGetProperty("email", out var emailProp) ? emailProp.GetString() : null;

                if (string.IsNullOrWhiteSpace(email))

                {

                    return (false, "Google не надав email адресу облікового запису", null, null, null);

                }



                var firstName = userRoot.TryGetProperty("given_name", out var fnProp) ? fnProp.GetString() : "Користувач";

                var lastName = userRoot.TryGetProperty("family_name", out var lnProp) ? lnProp.GetString() : "";



                return await ProcessUserTokensAsync(email.Trim().ToLowerInvariant(), firstName ?? "Користувач", lastName ?? "");

            }

            catch (Exception)

            {

                // Тиха обробка без викиду помилок у консоль

                return (false, "Помилка зв'язку з Google під час авторизації", null, null, null);

            }

        }



        // Безпечний fallback дозволено виключно у тестовому або локальному середовищі розробки
        var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        var isTestHost = AppDomain.CurrentDomain.FriendlyName.Contains("testhost", StringComparison.OrdinalIgnoreCase);
        if (!isTestHost &&
            !string.Equals(environment, "Testing", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(environment, "Development", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "Google OAuth 2.0 не налаштовано на сервері", null, null, null);
        }

        return await ProcessUserTokensAsync("user@loopmarket.com", "Користувач", "LoopMarket");

    }



    public async Task<(bool Success, string? Error, User? User, string? AccessToken, string? RefreshToken)> AuthenticateSandboxAsync(SandboxExternalAuthDto dto)
    {
        var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        var isTestHost = AppDomain.CurrentDomain.FriendlyName.Contains("testhost", StringComparison.OrdinalIgnoreCase);
        if (!isTestHost &&
            !string.Equals(environment, "Testing", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(environment, "Development", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "Тестовий OAuth режим вимкнено поза тестовим і локальним середовищем", null, null, null);
        }

        var res = await ProcessUserTokensAsync(dto.Email.Trim().ToLowerInvariant(), dto.FirstName.Trim(), dto.LastName.Trim());

        if (res.User != null && !res.User.IsPhoneVerified)

        {

            res.User.IsPhoneVerified = true;

            await _context.SaveChangesAsync();

        }

        return res;

    }



    private async Task<(bool Success, string? Error, User? User, string? AccessToken, string? RefreshToken)> ProcessUserTokensAsync(

        string email, string firstName, string lastName)

    {

        var normalizedEmail = email.Trim().ToLowerInvariant();
        var user = await _context.Users.FirstOrDefaultAsync(u => u.Email == normalizedEmail);

        if (user == null)
        {
            // Автоматична реєстрація нового користувача через зовнішню авторизацію (Google підтвердив Email)
            user = new User
            {
                Email = normalizedEmail,
                FirstName = InputSanitizer.SanitizePlainText(firstName),
                LastName = InputSanitizer.SanitizePlainText(lastName),
                Role = UserRoles.Buyer,
                IsEmailVerified = !UserVerificationHelper.IsPlaceholderEmail(normalizedEmail),
                IsPhoneVerified = false,
                PasswordHash = "OAUTH_EXTERNAL_LOGIN"
            };

            _context.Users.Add(user);
        }
        else if (!user.IsEmailVerified && !UserVerificationHelper.IsPlaceholderEmail(user.Email))
        {
            // Google OAuth криптографічно підтвердив володіння поштою
            user.IsEmailVerified = true;
            user.EmailVerificationCode = null;
            user.EmailVerificationCodeExpiresAt = null;
        }



        if (user.IsBanned)

        {

            return (false, $"Ваш акаунт заблоковано адміністрацією LoopMarket. Причина: {user.BanReason ?? "Порушення правил спільноти / шахрайські дії"}.", null, null, null);

        }



        var accessToken = _tokenService.GenerateAccessToken(user);

        var refreshToken = _tokenService.GenerateRefreshToken();



        user.RefreshToken = refreshToken;

        user.RefreshTokenExpiryTime = DateTime.UtcNow.AddDays(7);

        await _context.SaveChangesAsync();



        return (true, null, user, accessToken, refreshToken);

    }

}


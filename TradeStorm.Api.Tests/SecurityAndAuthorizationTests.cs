using System;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using TradeStorm.Api.DTOs;
using TradeStorm.Api.Models;
using Xunit;

namespace TradeStorm.Api.Tests;

/// <summary>
/// Інтеграційні тести для Етапу 6: «Авторизація та захист від типових атак»
/// </summary>
public class SecurityAndAuthorizationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public SecurityAndAuthorizationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Response_ShouldContainOWASPSecurityHeaders()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Перевірка наявності обов'язкових OWASP Security Headers (Пр. №20)
        Assert.True(response.Headers.Contains("X-Content-Type-Options"), "Відсутній заголовок X-Content-Type-Options");
        Assert.True(response.Headers.Contains("X-Frame-Options"), "Відсутній заголовок X-Frame-Options");
        Assert.True(response.Headers.Contains("Referrer-Policy"), "Відсутній заголовок Referrer-Policy");
        Assert.True(response.Headers.Contains("X-XSS-Protection"), "Відсутній заголовок X-XSS-Protection");
        Assert.True(response.Headers.Contains("Permissions-Policy"), "Відсутній заголовок Permissions-Policy");
        Assert.True(response.Headers.Contains("Content-Security-Policy"), "Відсутній заголовок Content-Security-Policy");
    }

    [Fact]
    public async Task UnauthenticatedUser_AccessingProtectedEndpoint_ShouldReturnUnauthorized401()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = null;

        var response = await client.GetAsync("/api/users/me");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task RBAC_BuyerCannotAccessAdminEndpoint_ShouldReturnForbidden403()
    {
        var client = _factory.CreateClient();

        // 1. Реєструємо звичайного користувача (Buyer)
        var buyerEmail = $"buyer_{Guid.NewGuid():N}@loopmarket.com";
        var buyerPhone = $"38095{Random.Shared.Next(1000000, 9999999)}";
        var regDto = new CreateUserDto
        {
            FirstName = "Покупець",
            LastName = "Тестовий",
            Email = buyerEmail,
            Password = "Password123!",
            PhoneNumber = buyerPhone
        };
        var regRes = await client.PostAsJsonAsync("/api/users", regDto);
        Assert.Equal(HttpStatusCode.OK, regRes.StatusCode);

        // 2. Логінимося як Buyer
        var loginRes = await client.PostAsJsonAsync("/api/users/login", new LoginDto
        {
            Email = buyerEmail,
            Password = "Password123!"
        });
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);

        var loginJson = await loginRes.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(loginJson);
        var token = doc.RootElement.GetProperty("token").GetString();

        // 3. Спроба виконати дію адміністратора (перегляд списку користувачів адмін-панелі)
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var adminRes = await client.GetAsync("/api/users/admin/all");

        // RBAC: роль Buyer повинна отримувати 403 Forbidden!
        Assert.Equal(HttpStatusCode.Forbidden, adminRes.StatusCode);
    }

    [Fact]
    public async Task AdminApi_UnauthenticatedVisitor_ShouldReturnUnauthorized401()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = null;

        var response = await client.GetAsync("/api/admin/audit-logs");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task NotFoundPage_ShouldBeAccessible()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync("/404.html");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ForgedUnsignedAdminJwt_OnAdminExportAndDiagnostics_ShouldReturnUnauthorized401()
    {
        var client = _factory.CreateClient();

        // Підроблений JWT з role="Admin" і довільним підписом (alg: HS256, але підпис невірний)
        static string Base64Url(string text) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var header = Base64Url("{\"alg\":\"HS256\",\"typ\":\"JWT\"}");
        var payload = Base64Url("{\"sub\":\"1\",\"role\":\"Admin\",\"exp\":4102444800}");
        var forgedJwt = $"{header}.{payload}.{Base64Url("forged-signature-invalid")}";

        var exportByQuery = await client.GetAsync($"/api/admin/export/users?token={Uri.EscapeDataString(forgedJwt)}");
        Assert.Equal(HttpStatusCode.Unauthorized, exportByQuery.StatusCode);

        var emailStatusByQuery = await client.GetAsync($"/api/admin/email-status?token={Uri.EscapeDataString(forgedJwt)}");
        Assert.Equal(HttpStatusCode.Unauthorized, emailStatusByQuery.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", forgedJwt);
        var exportByHeader = await client.GetAsync("/api/admin/export/orders");
        Assert.Equal(HttpStatusCode.Unauthorized, exportByHeader.StatusCode);
    }

    [Fact]
    public async Task Overposting_RegisterAndUpdateProfile_CannotEscalateRoleOrPrivileges()
    {
        var client = _factory.CreateClient();
        var email = $"overpost_{Guid.NewGuid():N}@loopmarket.com";
        var phone = $"38096{Random.Shared.Next(1000000, 9999999)}";

        // Спроба overposting під час реєстрації (передаємо role="Admin", isPremium=true)
        var regRes = await client.PostAsJsonAsync("/api/users", new
        {
            firstName = "Оверпост",
            lastName = "Тестер",
            email,
            phoneNumber = phone,
            password = "Password123!",
            role = "Admin",
            isPremium = true,
            isPhoneVerified = true
        });
        Assert.Equal(HttpStatusCode.OK, regRes.StatusCode);

        var loginRes = await client.PostAsJsonAsync("/api/users/login", new LoginDto
        {
            Email = email,
            Password = "Password123!"
        });
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);
        using var loginDoc = JsonDocument.Parse(await loginRes.Content.ReadAsStringAsync());
        var token = loginDoc.RootElement.GetProperty("token").GetString()!;
        Assert.Equal(UserRoles.Buyer, loginDoc.RootElement.GetProperty("role").GetString());

        // Спроба overposting при оновленні профілю
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var profileRes = await client.PutAsJsonAsync("/api/users/profile", new
        {
            firstName = "Оновлений",
            lastName = "Користувач",
            role = "Admin",
            isPremium = true,
            isBanned = false
        });
        Assert.Equal(HttpStatusCode.OK, profileRes.StatusCode);

        // Користувач все одно не має доступу до адмін-ендпоінтів
        var adminRes = await client.GetAsync("/api/users/admin/all");
        Assert.Equal(HttpStatusCode.Forbidden, adminRes.StatusCode);
    }

    [Fact]
    public async Task SqlInjectionPayload_InSearchQuery_ShouldBeSafelyParameterized()
    {
        var client = _factory.CreateClient();
        var sqliPayload = Uri.EscapeDataString("' OR '1'='1'; DROP TABLE Users; --");
        var response = await client.GetAsync($"/api/listings?search={sqliPayload}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Переконуємось, що БД залишилась цілою
        var healthRes = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, healthRes.StatusCode);
    }

    [Fact]
    public async Task RevokedSession_AccessTokenAfterLogout_ShouldReturnUnauthorized401()
    {
        var client = _factory.CreateClient();
        var email = $"revoke_{Guid.NewGuid():N}@loopmarket.com";
        var phone = $"38093{Random.Shared.Next(1000000, 9999999)}";

        var regRes = await client.PostAsJsonAsync("/api/users", new CreateUserDto
        {
            FirstName = "Сесія",
            LastName = "Тест",
            Email = email,
            PhoneNumber = phone,
            Password = "Password123!"
        });
        Assert.Equal(HttpStatusCode.OK, regRes.StatusCode);

        var loginRes = await client.PostAsJsonAsync("/api/users/login", new LoginDto
        {
            Email = email,
            Password = "Password123!"
        });
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);
        using var loginDoc = JsonDocument.Parse(await loginRes.Content.ReadAsStringAsync());
        var token = loginDoc.RootElement.GetProperty("token").GetString()!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var meBefore = await client.GetAsync("/api/users/me");
        Assert.Equal(HttpStatusCode.OK, meBefore.StatusCode);

        var revokeRes = await client.PostAsync("/api/users/revoke", null);
        Assert.Equal(HttpStatusCode.OK, revokeRes.StatusCode);

        var meAfter = await client.GetAsync("/api/users/me");
        Assert.Equal(HttpStatusCode.Unauthorized, meAfter.StatusCode);
    }
}

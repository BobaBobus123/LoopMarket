using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace TradeStorm.Api.Tests;

public class PremiumAndSecurityGatingTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public PremiumAndSecurityGatingTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GetSubscriptionPlans_ShouldReturnPublicPlans()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync("/api/subscriptions/plans");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
        Assert.True(doc.RootElement.GetArrayLength() >= 2);
    }

    [Fact]
    public async Task PublicUser_CanAccessDocsAndOpenApiSpecification()
    {
        var client = _factory.CreateClient();

        var docsRes = await client.GetAsync("/docs.html");
        Assert.Equal(HttpStatusCode.OK, docsRes.StatusCode);
        var docsHtml = await docsRes.Content.ReadAsStringAsync();
        Assert.Contains("Документація платформи LoopMarket", docsHtml);
        Assert.Contains("<span class=\"endpoint-path\">/health</span>", docsHtml);
        Assert.DoesNotContain("setAuthPreset", docsHtml);
        Assert.DoesNotContain("nikitazhidenko@gmail.com", docsHtml);
        Assert.DoesNotContain("\"123456\"", docsHtml);
        Assert.Contains("executeApiTest('ep-card-sec-status', 'GET', '/api/system/security-status', true)", docsHtml);

        var openApiRes = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, openApiRes.StatusCode);
        Assert.Equal("application/json", openApiRes.Content.Headers.ContentType?.MediaType);
        using var openApiDoc = JsonDocument.Parse(await openApiRes.Content.ReadAsStringAsync());
        var paths = openApiDoc.RootElement.GetProperty("paths")
            .EnumerateObject()
            .ToDictionary(path => path.Name, path => path.Value, StringComparer.OrdinalIgnoreCase);
        Assert.True(paths.TryGetValue("/api/auth/captcha", out var captchaPath));
        Assert.True(captchaPath.TryGetProperty("get", out _));
        Assert.True(paths.TryGetValue("/api/brands", out var brandsPath));
        Assert.True(brandsPath.TryGetProperty("get", out _));
        Assert.Equal("public", brandsPath.GetProperty("get").GetProperty("x-loopmarket-auth").GetString());
        Assert.Equal("roles:Admin", brandsPath.GetProperty("post").GetProperty("x-loopmarket-auth").GetString());
        Assert.True(paths.TryGetValue("/api/admin/announcement/active", out var announcementPath));
        Assert.Equal("public", announcementPath.GetProperty("get").GetProperty("x-loopmarket-auth").GetString());
        Assert.True(paths.TryGetValue("/api/favorites", out var favoritesPath));
        Assert.Equal("bearer", favoritesPath.GetProperty("get").GetProperty("x-loopmarket-auth").GetString());
        Assert.True(paths.TryGetValue("/api/system/security-status", out var securityStatusPath));
        Assert.Equal("roles:Admin", securityStatusPath.GetProperty("get").GetProperty("x-loopmarket-auth").GetString());
        Assert.True(paths.TryGetValue("/api/admin/audit-logs", out var auditPath));
        Assert.True(auditPath.TryGetProperty("get", out _));
        Assert.True(paths.TryGetValue("/api/admin/export/users", out var exportUsersPath));
        Assert.Equal("roles:Admin", exportUsersPath.GetProperty("get").GetProperty("x-loopmarket-auth").GetString());
        Assert.True(paths.TryGetValue("/api/users/forgot-password/start", out var passwordResetPath));
        Assert.True(passwordResetPath.TryGetProperty("post", out _));

        var docsAliasRes = await client.GetAsync("/docs");
        Assert.Equal(HttpStatusCode.OK, docsAliasRes.StatusCode);

        var swaggerRes = await client.GetAsync("/swagger");
        Assert.Equal(HttpStatusCode.OK, swaggerRes.StatusCode);

        var apiDocsRes = await client.GetAsync("/api-docs");
        Assert.Equal(HttpStatusCode.OK, apiDocsRes.StatusCode);
    }

    [Fact]
    public async Task NonPremiumUser_UploadingVideo_ShouldBeForbidden()
    {
        var client = _factory.CreateClient();

        // Register buyer user
        var email = $"buyer_{Guid.NewGuid():N}@loopmarket.com";
        var regDto = new
        {
            firstName = "Тест",
            lastName = "Покупець",
            email = email,
            password = "Password123!",
            phoneNumber = "+380501112233"
        };

        var regRes = await client.PostAsync("/api/users/register", new StringContent(
            JsonSerializer.Serialize(regDto), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, regRes.StatusCode);

        var loginRes = await client.PostAsync("/api/users/login", new StringContent(
            JsonSerializer.Serialize(new { email = email, password = "Password123!" }),
            Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);

        var loginJson = await loginRes.Content.ReadAsStringAsync();
        using var loginDoc = JsonDocument.Parse(loginJson);
        var token = loginDoc.RootElement.GetProperty("token").GetString();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Check subscription status
        var statusRes = await client.GetAsync("/api/subscriptions/status");
        Assert.Equal(HttpStatusCode.OK, statusRes.StatusCode);
        var statusJson = await statusRes.Content.ReadAsStringAsync();
        using var statusDoc = JsonDocument.Parse(statusJson);
        Assert.False(statusDoc.RootElement.GetProperty("isPremium").GetBoolean());

        // Attempting to upload video as non-premium
        using var form = new MultipartFormDataContent();
        var mp4Bytes = new byte[] { 0x00, 0x00, 0x00, 0x20, 0x66, 0x74, 0x79, 0x70, 0x69, 0x73, 0x6F, 0x6D };
        var fileContent = new ByteArrayContent(mp4Bytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        form.Add(fileContent, "file", "test_video.mp4");

        var uploadRes = await client.PostAsync("/api/listings/upload-video", form);
        Assert.Equal(HttpStatusCode.Forbidden, uploadRes.StatusCode);

        // Now checkout subscription
        var checkoutRes = await client.PostAsync("/api/subscriptions/checkout", new StringContent(
            JsonSerializer.Serialize(new { planId = "pro_monthly", paymentMethod = "card" }),
            Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, checkoutRes.StatusCode);

        // Upload video again - now user is PRO
        using var form2 = new MultipartFormDataContent();
        var fileContent2 = new ByteArrayContent(mp4Bytes);
        fileContent2.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        form2.Add(fileContent2, "file", "test_video2.mp4");

        var uploadRes2 = await client.PostAsync("/api/listings/upload-video", form2);
        Assert.Equal(HttpStatusCode.OK, uploadRes2.StatusCode);
    }
}

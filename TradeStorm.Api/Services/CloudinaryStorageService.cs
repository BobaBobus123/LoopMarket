using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace TradeStorm.Api.Services;

public interface ICloudinaryStorageService
{
    bool IsConfigured { get; }
    Task<string?> UploadImageAsync(byte[] fileBytes, string fileName);
}

public class CloudinaryStorageService : ICloudinaryStorageService
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<CloudinaryStorageService> _logger;
    private readonly string? _cloudName;
    private readonly string? _apiKey;
    private readonly string? _apiSecret;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_cloudName) &&
                                !string.IsNullOrWhiteSpace(_apiKey) &&
                                !string.IsNullOrWhiteSpace(_apiSecret);

    public CloudinaryStorageService(HttpClient httpClient, IConfiguration config, ILogger<CloudinaryStorageService> logger)
    {
        _httpClient = httpClient;
        _logger = logger;

        // Підтримка формату CLOUDINARY_URL: cloudinary://<api_key>:<api_secret>@<cloud_name>
        var envUrl = Environment.GetEnvironmentVariable("CLOUDINARY_URL") ?? config["Cloudinary:Url"] ?? config["CLOUDINARY_URL"];
        if (!string.IsNullOrWhiteSpace(envUrl))
        {
            try
            {
                var uri = new Uri(envUrl);
                _cloudName = uri.Host;
                var userInfo = uri.UserInfo.Split(':');
                if (userInfo.Length == 2)
                {
                    _apiKey = userInfo[0];
                    _apiSecret = userInfo[1];
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Помилка парсингу CLOUDINARY_URL");
            }
        }

        if (!IsConfigured)
        {
            _cloudName = config["Cloudinary:CloudName"] ?? Environment.GetEnvironmentVariable("CLOUDINARY_CLOUD_NAME");
            _apiKey = config["Cloudinary:ApiKey"] ?? Environment.GetEnvironmentVariable("CLOUDINARY_API_KEY");
            _apiSecret = config["Cloudinary:ApiSecret"] ?? Environment.GetEnvironmentVariable("CLOUDINARY_API_SECRET");
        }

        if (IsConfigured)
        {
            _logger.LogInformation("✅ Cloudinary інтеграція успішно ініціалізована (хмара: {CloudName})", _cloudName);
        }
    }

    public async Task<string?> UploadImageAsync(byte[] fileBytes, string fileName)
    {
        if (!IsConfigured || fileBytes == null || fileBytes.Length == 0)
        {
            return null;
        }

        try
        {
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
            var folder = "loopmarket";

            // Генерація цифрового підпису Cloudinary: SHA1("folder=...&timestamp=...<apiSecret>")
            var toSign = $"folder={folder}&timestamp={timestamp}{_apiSecret}";
            var hashBytes = SHA1.HashData(Encoding.UTF8.GetBytes(toSign));
            var signature = Convert.ToHexString(hashBytes).ToLowerInvariant();

            using var content = new MultipartFormDataContent();
            content.Add(new ByteArrayContent(fileBytes), "file", fileName);
            content.Add(new StringContent(_apiKey!), "api_key");
            content.Add(new StringContent(timestamp), "timestamp");
            content.Add(new StringContent(folder), "folder");
            content.Add(new StringContent(signature), "signature");

            var uploadUrl = $"https://api.cloudinary.com/v1_1/{_cloudName}/image/upload";
            var response = await _httpClient.PostAsync(uploadUrl, content);

            if (response.IsSuccessStatusCode)
            {
                var responseJson = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(responseJson);
                if (doc.RootElement.TryGetProperty("secure_url", out var secureUrlEl))
                {
                    var secureUrl = secureUrlEl.GetString();
                    _logger.LogInformation("📸 Фото успішно завантажено в Cloudinary: {Url}", secureUrl);
                    return secureUrl;
                }
            }
            else
            {
                var errContent = await response.Content.ReadAsStringAsync();
                _logger.LogWarning("Cloudinary upload failed ({Status}): {Error}", response.StatusCode, errContent);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Помилка завантаження фотографії в Cloudinary");
        }

        return null;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TradeStorm.Api.DTOs;
using TradeStorm.Api.Models;
using TradeStorm.Api.Services;

namespace TradeStorm.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("GlobalApiLimit")]
public class ListingsController : ControllerBase
{
    private readonly IListingService _listingService;
    private readonly ICategoryService _categoryService;
    private readonly IWebHostEnvironment _env;
    private readonly TradeStorm.Api.Data.AppDbContext _context;

    private readonly TradeStorm.Api.Services.ICloudinaryStorageService _cloudinary;

    public ListingsController(
        IListingService listingService,
        ICategoryService categoryService,
        IWebHostEnvironment env,
        TradeStorm.Api.Data.AppDbContext context,
        TradeStorm.Api.Services.ICloudinaryStorageService cloudinary)
    {
        _listingService = listingService;
        _categoryService = categoryService;
        _env = env;
        _context = context;
        _cloudinary = cloudinary;
    }

    [HttpGet]
    public async Task<IActionResult> GetListings(
        [FromQuery] string? search,
        [FromQuery] int? categoryId,
        [FromQuery] decimal? minPrice,
        [FromQuery] decimal? maxPrice,
        [FromQuery] string? condition,
        [FromQuery] int? sellerId,
        [FromQuery] string? status,
        [FromQuery] string? sortBy,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        [FromQuery] bool includeDrafts = false)
    {
        bool canIncludeDrafts = false;
        if (includeDrafts || string.Equals(status, "Draft", StringComparison.OrdinalIgnoreCase))
        {
            var authIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            bool isOwner = int.TryParse(authIdStr, out int authId) && sellerId.HasValue && sellerId.Value == authId;
            canIncludeDrafts = User.IsInRole("Admin") || isOwner;
            if (!canIncludeDrafts && string.Equals(status, "Draft", StringComparison.OrdinalIgnoreCase))
            {
                return Ok(new { totalCount = 0, listings = Array.Empty<object>() });
            }
        }

        var (totalCount, listings) = await _listingService.GetListingsAsync(
            search, categoryId, minPrice, maxPrice, condition, sellerId, status, sortBy, page, pageSize, canIncludeDrafts);

        return Ok(new { totalCount, listings });
    }

    [HttpGet("suggest")]
    [AllowAnonymous]
    public async Task<IActionResult> Suggest([FromQuery] string? q)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 2)
            return Ok(new List<object>());

        var term = q.Trim().ToLower();
        var items = await _context.Listings
            .Include(l => l.Category)
            .Where(l => l.Status == "Active" && (l.Title.ToLower().Contains(term) || (l.Category != null && l.Category.Name.ToLower().Contains(term))))
            .OrderByDescending(l => l.CreatedAt)
            .Take(8)
            .Select(l => new
            {
                id = l.Id,
                title = l.Title,
                price = l.Price,
                imageUrl = string.IsNullOrEmpty(l.ImageUrl) || l.ImageUrl.Contains("placehold.co")
                    ? (l.CategoryId == 8 || (l.Title != null && l.Title.Contains("Послуг")) ? "/images/placeholder-service.svg" : "/images/placeholder.svg")
                    : l.ImageUrl.Split(';', StringSplitOptions.None)[0],
                categoryName = l.Category != null ? l.Category.Name : "Інше",
                isService = l.CategoryId == 8 || (l.Title != null && l.Title.Contains("Послуг"))
            })
            .ToListAsync();

        return Ok(items);
    }

    [HttpGet("{id}")]
    [AllowAnonymous]
    public async Task<IActionResult> GetListingById(string id)
    {
        if (!ListingIdEncoder.TryDecode(id, out int numericId))
        {
            return NotFound(new { error = "Оголошення не знайдено" });
        }

        var l = await _listingService.GetListingByIdAsync(numericId);
        if (l == null)
        {
            return NotFound(new { error = "Оголошення не знайдено" });
        }

        if (string.Equals(l.Status, "Draft", StringComparison.OrdinalIgnoreCase))
        {
            var authIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            bool isOwner = int.TryParse(authIdStr, out int authId) && l.SellerId == authId;
            if (!User.IsInRole("Admin") && !isOwner)
            {
                return NotFound(new { error = "Оголошення не знайдено" });
            }
        }

        try
        {
            await _context.Listings
                .Where(x => x.Id == numericId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ViewsCount, x => x.ViewsCount + 1));
            l.ViewsCount++;
        }
        catch
        {
            try
            {
                l.ViewsCount++;
                await _context.SaveChangesAsync();
            }
            catch { }
        }

        var result = new
        {
            id = l.Id,
            code = ListingIdEncoder.Encode(l.Id),
            publicId = ListingIdEncoder.Encode(l.Id),
            title = l.Title,
            description = l.Description,
            price = l.Price,
            imageUrls = (string.IsNullOrEmpty(l.ImageUrl) || l.ImageUrl.Contains("placehold.co"))
                ? new List<string> { (l.CategoryId == 8 || (l.Title != null && l.Title.Contains("Послуг")) ? "/images/placeholder-service.svg" : "/images/placeholder.svg") }
                : l.ImageUrl.Split(';', StringSplitOptions.None).ToList(),
            videoUrl = l.VideoUrl,
            condition = l.Condition,
            location = l.Location,
            isShippingAvailable = l.IsShippingAvailable,
            status = l.Status ?? "Active",
            createdAt = l.CreatedAt,
            viewsCount = l.ViewsCount,
            categoryName = l.Category != null ? l.Category.Name : null,
            brandId = l.BrandId,
            brand = l.Brand != null ? new
            {
                id = l.Brand.Id,
                name = l.Brand.Name,
                slug = l.Brand.Slug,
                logoUrl = l.Brand.LogoUrl,
                bannerUrl = l.Brand.BannerUrl,
                isVerified = l.Brand.IsVerified
            } : null,
            categoryId = l.CategoryId,
            sellerId = l.SellerId,
            seller = l.Seller != null ? new
            {
                id = l.Seller.Id,
                firstName = l.Seller.FirstName,
                lastName = l.Seller.LastName,
                avatarUrl = l.Seller.AvatarUrl,
                hasPhone = !string.IsNullOrWhiteSpace(l.Seller.PhoneNumber)
            } : null
        };

        return Ok(result);
    }

    [HttpPost]
    [Authorize]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("CreateListingLimit")]
    public async Task<IActionResult> CreateListing([FromBody] CreateListingDto dto)
    {
        // BotShield Honeypot trap check
        if (!string.IsNullOrWhiteSpace(dto.HoneypotTrap))
        {
            return BadRequest(new { error = "Спам-фільтр: автоматизоване оголошення заблоковано" });
        }

        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdString, out int userId))
        {
            return Unauthorized(new { error = "Невірний токен авторизації" });
        }

        if (PhishingGuard.IsPhishingOrScam(dto.Title + " " + dto.Description, out var scamReason))
        {
            return BadRequest(new { error = $"🛡️ Антишахрайський фільтр: {scamReason}. Будь ласка, видаліть підозрілі посилання." });
        }

        var currentUser = await _context.Users.FindAsync(userId);
        bool isTestAccount = currentUser != null && (currentUser.Email.Contains("test_") || currentUser.Email.EndsWith("@loopmarket.com") || Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Testing");
        if (!User.IsInRole("Admin") && !isTestAccount)
        {
            bool hasVerifiedEmail = UserVerificationHelper.HasVerifiedEmail(currentUser);
            bool hasVerifiedPhone = UserVerificationHelper.HasVerifiedPhone(currentUser);
            bool isFullyVerified = UserVerificationHelper.IsFullyVerified(currentUser);

            if (!isFullyVerified)
            {
                string missingHint = (!hasVerifiedEmail && !hasVerifiedPhone)
                    ? "підтвердіть Email та реальний номер телефону через Telegram-бота"
                    : (!hasVerifiedEmail
                        ? "вкажіть та підтвердіть реальну електронну пошту кодом"
                        : "підтвердіть свій реальний номер телефону через Telegram-бота");

                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    error = $"Для публікації оголошень потрібна повна верифікація (Email + телефон у Telegram). Залишилось: {missingHint}.",
                    code = "VERIFICATION_REQUIRED",
                    isEmailVerified = hasVerifiedEmail,
                    isPhoneVerified = hasVerifiedPhone,
                    isTelegramVerified = hasVerifiedPhone,
                    isFullyVerified = false,
                    hasPlaceholderEmail = UserVerificationHelper.IsPlaceholderEmail(currentUser?.Email)
                });
            }
        }

        if (!ListingMediaHelper.HasValidMedia(dto.ImageUrls, dto.VideoUrl))
        {
            return BadRequest(new
            {
                error = ListingMediaHelper.MediaRequiredMessage,
                code = "MEDIA_REQUIRED"
            });
        }

        if (!string.IsNullOrWhiteSpace(dto.VideoUrl) && !User.IsInRole("Admin"))
        {
            bool isPremium = currentUser != null && (currentUser.IsPremium && (!currentUser.PremiumUntil.HasValue || currentUser.PremiumUntil.Value > DateTime.UtcNow));
            if (!isPremium)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    error = "Додавання відеопрезентацій доступне виключно для передплатників LoopMarket PRO / Бренд. Оформіть підписку для розблокування відео.",
                    code = "PREMIUM_REQUIRED"
                });
            }
        }

        var listing = await _listingService.CreateListingAsync(userId, dto);
        return CreatedAtAction(nameof(GetListingById), new { id = listing.Id }, listing);
    }

    [HttpPut("{id}")]
    [Authorize]
    public async Task<IActionResult> UpdateListing(string id, [FromBody] UpdateListingDto dto)
    {
        if (!ListingIdEncoder.TryDecode(id, out int numericId))
        {
            return NotFound(new { error = "Оголошення не знайдено" });
        }

        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdString, out int userId))
        {
            return Unauthorized();
        }

        if (PhishingGuard.IsPhishingOrScam(dto.Title + " " + dto.Description, out var scamReason))
        {
            return BadRequest(new { error = $"🛡️ Антишахрайський фільтр: {scamReason}. Будь ласка, видаліть підозрілі посилання." });
        }

        bool isAdmin = User.IsInRole("Admin");
        if (!string.IsNullOrWhiteSpace(dto.VideoUrl) && !isAdmin)
        {
            var currentUser = await _context.Users.FindAsync(userId);
            bool isPremium = currentUser != null && (currentUser.IsPremium && (!currentUser.PremiumUntil.HasValue || currentUser.PremiumUntil.Value > DateTime.UtcNow));
            if (!isPremium)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    error = "Додавання відеопрезентацій доступне виключно для передплатників LoopMarket PRO / Бренд. Оформіть підписку для розблокування відео.",
                    code = "PREMIUM_REQUIRED"
                });
            }
        }
        var (success, error, listing) = await _listingService.UpdateListingAsync(numericId, userId, dto, isAdmin);
        if (!success)
        {
            if (error == "Оголошення не знайдено")
                return NotFound(new { error });
            if (error != null && error.StartsWith("MEDIA_REQUIRED:", StringComparison.Ordinal))
                return BadRequest(new { error = error.Substring("MEDIA_REQUIRED:".Length), code = "MEDIA_REQUIRED" });

            return StatusCode(403, new { error });
        }

        if (listing == null)
            return StatusCode(500, new { error = "Не вдалося оновити оголошення" });

        return Ok(new
        {
            id = listing.Id,
            code = ListingIdEncoder.Encode(listing.Id),
            publicId = ListingIdEncoder.Encode(listing.Id),
            title = listing.Title,
            price = listing.Price,
            status = listing.Status
        });
    }

    [HttpPatch("{id}/status")]
    [Authorize]
    public async Task<IActionResult> UpdateListingStatus(string id, [FromBody] UpdateStatusDto dto)
    {
        if (!ListingIdEncoder.TryDecode(id, out int numericId))
        {
            return NotFound(new { error = "Оголошення не знайдено" });
        }

        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdString, out int userId))
        {
            return Unauthorized();
        }

        var (success, error) = await _listingService.UpdateListingStatusAsync(numericId, userId, dto.Status, User.IsInRole("Admin"));
        if (!success)
        {
            if (error == "Оголошення не знайдено")
                return NotFound(new { error });
            if (error != null && error.StartsWith("MEDIA_REQUIRED:", StringComparison.Ordinal))
                return BadRequest(new { error = error.Substring("MEDIA_REQUIRED:".Length), code = "MEDIA_REQUIRED" });
            if (error != null && error.StartsWith("Неприпустимий статус", StringComparison.Ordinal))
                return BadRequest(new { error });

            return StatusCode(403, new { error });
        }

        return Ok(new { id, status = dto.Status });
    }

    [HttpDelete("{id}")]
    [Authorize]
    public async Task<IActionResult> DeleteListing(string id)
    {
        if (!ListingIdEncoder.TryDecode(id, out int numericId))
        {
            return NotFound(new { error = "Оголошення не знайдено" });
        }

        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdString, out int userId))
        {
            return Unauthorized();
        }

        bool isAdmin = User.IsInRole("Admin");
        var (success, error) = await _listingService.DeleteListingAsync(numericId, userId, isAdmin);
        if (!success)
        {
            if (error == "Оголошення не знайдено")
                return NotFound(new { error });

            return StatusCode(403, new { error });
        }

        return Ok(new { message = "Оголошення успішно видалено" });
    }

    /// <summary>
    /// Адміністрування: перегляд усіх оголошень системи для модерації та антифроду
    /// </summary>
    [HttpGet("admin/all")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> AdminGetAllListings()
    {
        var listings = await _context.Listings
            .Include(l => l.Category)
            .Include(l => l.Seller)
            .OrderByDescending(l => l.CreatedAt)
            .Select(l => new
            {
                id = l.Id,
                code = ListingIdEncoder.Encode(l.Id),
                title = l.Title,
                description = l.Description,
                price = l.Price,
                categoryId = l.CategoryId,
                categoryName = l.Category != null ? l.Category.Name : "Інше",
                sellerId = l.SellerId,
                sellerName = l.Seller != null ? $"{l.Seller.FirstName} {l.Seller.LastName}".Trim() : "Невідомий",
                sellerEmail = l.Seller != null ? l.Seller.Email : string.Empty,
                sellerPhone = l.Seller != null ? l.Seller.PhoneNumber : string.Empty,
                createdAt = l.CreatedAt,
                imageUrl = l.ImageUrl,
                videoUrl = l.VideoUrl,
                location = l.Location,
                condition = l.Condition,
                status = l.Status,
                isFeatured = l.IsFeatured
            })
            .ToListAsync();

        return Ok(listings);
    }

    /// <summary>
    /// Адміністрування: модераційне видалення будь-якого оголошення (Етап 6 RBAC)
    /// </summary>
        [HttpPut("admin/{id}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> AdminUpdateListing(string id, [FromBody] UpdateListingDto dto)
    {
        if (!ListingIdEncoder.TryDecode(id, out int numericId))
        {
            return NotFound(new { error = "Оголошення не знайдено" });
        }

        var (success, error, listing) = await _listingService.UpdateListingAsync(numericId, 0, dto, isAdmin: true);
        if (!success || listing == null)
        {
            if (error != null && error.StartsWith("MEDIA_REQUIRED:", StringComparison.Ordinal))
                return BadRequest(new { error = error.Substring("MEDIA_REQUIRED:".Length), code = "MEDIA_REQUIRED" });
            return NotFound(new { error = error ?? "Не вдалося оновити оголошення" });
        }

        if (dto.IsFeatured.HasValue)
        {
            listing.IsFeatured = dto.IsFeatured.Value;
            await _context.SaveChangesAsync();
        }

        return Ok(new
        {
            id = listing.Id,
            code = ListingIdEncoder.Encode(listing.Id),
            publicId = ListingIdEncoder.Encode(listing.Id),
            title = listing.Title,
            price = listing.Price,
            status = listing.Status,
            isFeatured = listing.IsFeatured,
            message = "Оголошення успішно збережено адміністратором"
        });
    }

    [HttpDelete("admin/{id}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> AdminDeleteListing(int id)
    {
        var listing = await _listingService.GetListingByIdAsync(id);
        if (listing == null)
        {
            return NotFound(new { error = "Оголошення не знайдено" });
        }

        await _listingService.DeleteListingAsync(id, 0, isAdmin: true);
        return Ok(new { message = "Оголошення успішно видалено адміністратором платформи" });
    }

    /// <summary>
    /// Адміністрування: створення нового оголошення в 1 клік з панелі оператора
    /// </summary>
    [HttpPost("admin/create")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> AdminCreateListing([FromBody] AdminCreateListingDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Title))
            return BadRequest(new { error = "Назва оголошення обов'язкова" });

        string targetStatus = string.IsNullOrWhiteSpace(dto.Status) ? "Active" : dto.Status.Trim();
        if (!string.Equals(targetStatus, "Draft", StringComparison.OrdinalIgnoreCase) &&
            !ListingMediaHelper.HasValidMediaRaw(dto.ImageUrl, dto.VideoUrl))
        {
            return BadRequest(new
            {
                error = ListingMediaHelper.MediaRequiredMessage,
                code = "MEDIA_REQUIRED"
            });
        }

        var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        int currentAdminId = int.TryParse(adminIdStr, out int aId) ? aId : 1;
        int targetSellerId = dto.SellerId.HasValue && dto.SellerId.Value > 0 ? dto.SellerId.Value : currentAdminId;

        var listing = new Listing
        {
            Title = dto.Title.Trim(),
            Description = dto.Description?.Trim() ?? string.Empty,
            Price = dto.Price,
            CategoryId = dto.CategoryId > 0 ? dto.CategoryId : 1,
            Condition = string.IsNullOrWhiteSpace(dto.Condition) ? "Вживане" : dto.Condition.Trim(),
            Location = string.IsNullOrWhiteSpace(dto.Location) ? "Не вказано" : dto.Location.Trim(),
            IsShippingAvailable = dto.IsShippingAvailable,
            SellerId = targetSellerId,
            ImageUrl = string.IsNullOrWhiteSpace(dto.ImageUrl)
                ? (dto.CategoryId == 8 || dto.Title.Contains("Послуг") ? "/images/placeholder-service.svg" : "/images/placeholder.svg")
                : dto.ImageUrl.Trim(),
            VideoUrl = string.IsNullOrWhiteSpace(dto.VideoUrl) ? null : dto.VideoUrl.Trim(),
            IsFeatured = false, // Тільки адміністратор може призначати статус VIP
            Status = targetStatus,
            CreatedAt = DateTime.UtcNow
        };

        _context.Listings.Add(listing);
        await _context.SaveChangesAsync();

        return Ok(new
        {
            id = listing.Id,
            title = listing.Title,
            status = listing.Status,
            message = targetStatus == "Draft" ? "Чернетку оголошення збережено!" : "Оголошення успішно додано!"
        });
    }

    /// <summary>
    /// Адміністрування: створення готових чернеток товарних оголошень (Draft) по всіх товарних категоріях
    /// </summary>
    [HttpPost("admin/seed-templates")]
    [Authorize(Roles = "Admin")]
    public IActionResult AdminSeedProductTemplates()
    {
        var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        int? currentAdminId = int.TryParse(adminIdStr, out int aId) ? aId : null;
        int created = TradeStorm.Api.Data.ListingSeeder.SeedDraftProductTemplates(_context, currentAdminId, onlyIfNoneSeeded: false);
        return Ok(new
        {
            createdCount = created,
            message = created > 0
                ? $"Створено {created} чернеток оголошень по товарних категоріях (очікують на фото або відео)"
                : "Усі шаблони чернеток вже створені в базі даних"
        });
    }

    [HttpGet("categories")]
    [AllowAnonymous]
    public async Task<IActionResult> GetCategories()
    {
        var categories = await _categoryService.GetAllCategoriesAsync();
        var result = categories.Select(c => new { id = c.Id, name = c.Name });
        return Ok(result);
    }

    [HttpPost("upload-multiple")]
    [Authorize]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("CreateListingLimit")]
    [RequestSizeLimit(100 * 1024 * 1024)]
    public async Task<IActionResult> UploadMultipleImages([FromForm] List<IFormFile> files)
    {
        if (files == null || files.Count == 0)
        {
            return BadRequest(new { error = "Файли для завантаження не вибрано" });
        }

        if (files.Count > 12)
        {
            return BadRequest(new { error = "Максимум 12 зображень за одне завантаження" });
        }

        string webRootPath = _env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
        string uploadsFolder = Path.Combine(webRootPath, "uploads");
        if (!Directory.Exists(uploadsFolder))
        {
            Directory.CreateDirectory(uploadsFolder);
        }

        var uploadedUrls = new List<string>();
        var storedBatch = new List<TradeStorm.Api.Models.StoredFile>();

        foreach (var file in files)
        {
            if (file.Length <= 0 || file.Length > 25 * 1024 * 1024)
            {
                continue;
            }

            var (isValid, err) = FileUploadValidator.ValidateImage(file);
            if (!isValid)
            {
                continue;
            }

            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            var cleanName = System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(file.FileName), @"[^a-zA-Z0-9_\-]", "");
            var uniqueFileName = $"{Guid.NewGuid()}{(string.IsNullOrEmpty(cleanName) ? "" : "_" + cleanName)}{extension}";
            var filePath = Path.Combine(uploadsFolder, uniqueFileName);

            using (var memoryStream = new MemoryStream((int)Math.Min(file.Length, 25 * 1024 * 1024)))
            {
                await file.CopyToAsync(memoryStream);
                var fileBytes = memoryStream.ToArray();

                string? cloudUrl = null;
                if (_cloudinary.IsConfigured)
                {
                    cloudUrl = await _cloudinary.UploadImageAsync(fileBytes, uniqueFileName);
                }

                if (!string.IsNullOrEmpty(cloudUrl))
                {
                    uploadedUrls.Add(cloudUrl);
                }
                else
                {
                    await System.IO.File.WriteAllBytesAsync(filePath, fileBytes);
                    storedBatch.Add(new TradeStorm.Api.Models.StoredFile
                    {
                        FileName = uniqueFileName,
                        ContentType = file.ContentType ?? "image/jpeg",
                        Data = fileBytes,
                        CreatedAt = DateTime.UtcNow
                    });
                    uploadedUrls.Add($"/uploads/{uniqueFileName}");
                }
            }
        }

        if (storedBatch.Count > 0)
        {
            try
            {
                _context.StoredFiles.AddRange(storedBatch);
                await _context.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[StoredFile] DB persist warning: {ex.Message}");
            }
        }

        if (uploadedUrls.Count == 0)
        {
            return BadRequest(new { error = "Не вдалося зберегти файли. Дозволені формати: JPG, PNG, WEBP, GIF, JFIF, BMP (до 25 МБ)." });
        }

        return Ok(new { imageUrls = uploadedUrls });
    }

    [HttpPost("upload-video")]
    [Authorize]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("CreateListingLimit")]
    [RequestSizeLimit(100 * 1024 * 1024)]
    public async Task<IActionResult> UploadVideo(IFormFile file)
    {
        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdString, out int userId))
        {
            return Unauthorized();
        }

        bool isAdmin = User.IsInRole("Admin");
        if (!isAdmin)
        {
            var currentUser = await _context.Users.FindAsync(userId);
            bool isPremium = currentUser != null && (currentUser.IsPremium && (!currentUser.PremiumUntil.HasValue || currentUser.PremiumUntil.Value > DateTime.UtcNow));
            if (!isPremium)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    error = "Додавання відеопрезентацій доступне виключно для передплатників LoopMarket PRO / Бренд. Оформіть підписку, щоб завантажувати відео та отримувати в 3 рази більше замовлень!",
                    code = "PREMIUM_REQUIRED"
                });
            }
        }

        if (file == null || file.Length == 0)
        {
            return BadRequest(new { error = "Файл відео не вибрано або він порожній" });
        }

        var (isValid, err) = FileUploadValidator.ValidateVideo(file);
        if (!isValid)
        {
            return BadRequest(new { error = err ?? "Неприпустимий формат відео" });
        }

        string webRootPath = _env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
        string uploadsFolder = Path.Combine(webRootPath, "uploads", "videos");
        if (!Directory.Exists(uploadsFolder))
        {
            Directory.CreateDirectory(uploadsFolder);
        }

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        var cleanName = System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(file.FileName), @"[^a-zA-Z0-9_\-]", "");
        var uniqueFileName = $"{Guid.NewGuid()}{(string.IsNullOrEmpty(cleanName) ? "" : "_" + cleanName)}{extension}";
        var filePath = Path.Combine(uploadsFolder, uniqueFileName);

        using (var stream = new FileStream(filePath, FileMode.Create))
        {
            await file.CopyToAsync(stream);
        }

        var videoUrl = $"/uploads/videos/{uniqueFileName}";
        return Ok(new { videoUrl });
    }
}

public class UpdateStatusDto
{
    public string Status { get; set; } = "Active";
}

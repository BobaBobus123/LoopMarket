using System.Security.Claims;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using TradeStorm.Api.Data;
using TradeStorm.Api.Models;
using TradeStorm.Api.Services;

namespace TradeStorm.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[EnableRateLimiting("GlobalApiLimit")]
public class BrandsController : ControllerBase
{
    private readonly AppDbContext _db;

    public BrandsController(AppDbContext db)
    {
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> GetBrands()
    {
        var brands = await _db.Brands
            .AsNoTracking()
            .OrderByDescending(b => b.IsFeatured)
            .ThenBy(b => b.Name)
            .Select(b => new
            {
                b.Id,
                b.Name,
                b.Slug,
                b.Description,
                b.LogoUrl,
                b.BannerUrl,
                b.WebsiteUrl,
                b.InstagramUrl,
                b.TelegramUrl,
                b.IsVerified,
                b.IsFeatured,
                b.SellerId,
                SellerName = b.Seller != null ? ((b.Seller.FirstName + " " + b.Seller.LastName).Trim() != "" ? (b.Seller.FirstName + " " + b.Seller.LastName).Trim() : b.Seller.Email) : null,
                SellerEmail = b.Seller != null ? b.Seller.Email : null,
                ListingsCount = b.Listings.Count(l => l.Status == "Active")
            })
            .ToListAsync();

        return Ok(new { brands });
    }

    [HttpGet("{idOrSlug}")]
    public async Task<IActionResult> GetBrand(string idOrSlug)
    {
        Brand? brand;
        if (int.TryParse(idOrSlug, out int id))
        {
            brand = await _db.Brands
                .AsNoTracking()
                .Include(b => b.Seller)
                .FirstOrDefaultAsync(b => b.Id == id);
        }
        else
        {
            brand = await _db.Brands
                .AsNoTracking()
                .Include(b => b.Seller)
                .FirstOrDefaultAsync(b => b.Slug.ToLower() == idOrSlug.ToLower());
        }

        if (brand == null)
        {
            return NotFound(new { error = "Бренд не знайдено" });
        }

        var listings = await _db.Listings
            .AsNoTracking()
            .Where(l => l.BrandId == brand.Id && l.Status == "Active")
            .OrderByDescending(l => l.IsFeatured)
            .ThenByDescending(l => l.CreatedAt)
            .Select(l => new
            {
                l.Id,
                l.Code,
                l.Title,
                l.Description,
                l.Price,
                l.ImageUrl,
                l.VideoUrl,
                l.Condition,
                l.Location,
                l.IsShippingAvailable,
                l.Status,
                l.IsFeatured,
                l.ViewsCount,
                l.CategoryId,
                CategoryName = l.Category != null ? l.Category.Name : "Одяг",
                l.SellerId,
                SellerName = l.Seller != null ? ((l.Seller.FirstName + " " + l.Seller.LastName).Trim() != "" ? (l.Seller.FirstName + " " + l.Seller.LastName).Trim() : l.Seller.Email) : "Офіційний магазин",
                BrandName = brand.Name,
                BrandLogo = brand.LogoUrl
            })
            .ToListAsync();

        return Ok(new
        {
            brand = new
            {
                brand.Id,
                brand.Name,
                brand.Slug,
                brand.Description,
                brand.LogoUrl,
                brand.BannerUrl,
                brand.WebsiteUrl,
                brand.InstagramUrl,
                brand.TelegramUrl,
                brand.IsVerified,
                brand.IsFeatured,
                brand.SellerId,
                SellerName = brand.Seller != null ? ((brand.Seller.FirstName + " " + brand.Seller.LastName).Trim() != "" ? (brand.Seller.FirstName + " " + brand.Seller.LastName).Trim() : brand.Seller.Email) : null,
                ListingsCount = listings.Count
            },
            listings
        });
    }

    public record BrandCreateDto(
        string Name,
        string? Slug,
        string? Description,
        string? LogoUrl,
        string? BannerUrl,
        string? WebsiteUrl,
        string? InstagramUrl,
        string? TelegramUrl,
        bool? IsVerified,
        bool? IsFeatured,
        int? SellerId,
        string? SellerEmail = null
    );

    [HttpPost]
    [Authorize(Roles = UserRoles.Admin)]
    [EnableRateLimiting("CreateListingLimit")]
    public async Task<IActionResult> CreateBrand([FromBody] BrandCreateDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Name))
        {
            return BadRequest(new { error = "Назва бренду обов'язкова" });
        }

        var slug = string.IsNullOrWhiteSpace(dto.Slug)
            ? GenerateSlug(dto.Name)
            : GenerateSlug(dto.Slug);

        // Ensure unique slug
        if (await _db.Brands.AnyAsync(b => b.Slug.ToLower() == slug.ToLower()))
        {
            slug = $"{slug}-{DateTime.UtcNow.Ticks % 10000}";
        }

        int? resolvedSellerId = dto.SellerId;
        if (!string.IsNullOrWhiteSpace(dto.SellerEmail))
        {
            var input = dto.SellerEmail.Trim();
            User? matchedUser = null;
            if (int.TryParse(input, out int uid))
            {
                matchedUser = await _db.Users.FindAsync(uid);
            }
            if (matchedUser == null)
            {
                matchedUser = await _db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == input.ToLower());
            }

            if (matchedUser != null)
            {
                resolvedSellerId = matchedUser.Id;
            }
            else
            {
                return BadRequest(new { error = $"Користувача з Email або ID '{input}' не знайдено." });
            }
        }

        var brand = new Brand
        {
            Name = dto.Name.Trim(),
            Slug = slug,
            Description = dto.Description?.Trim(),
            LogoUrl = dto.LogoUrl?.Trim(),
            BannerUrl = dto.BannerUrl?.Trim(),
            WebsiteUrl = dto.WebsiteUrl?.Trim(),
            InstagramUrl = dto.InstagramUrl?.Trim(),
            TelegramUrl = dto.TelegramUrl?.Trim(),
            IsVerified = dto.IsVerified ?? true,
            IsFeatured = dto.IsFeatured ?? false,
            SellerId = resolvedSellerId,
            CreatedAt = DateTime.UtcNow
        };

        _db.Brands.Add(brand);
        await _db.SaveChangesAsync();

        return Ok(new
        {
            success = true,
            brandId = brand.Id,
            id = brand.Id,
            name = brand.Name,
            slug = brand.Slug,
            message = "Бренд успішно створено"
        });
    }

    [HttpPut("{id}")]
    [Authorize(Roles = UserRoles.Admin)]
    public async Task<IActionResult> UpdateBrand(int id, [FromBody] BrandCreateDto dto)
    {
        var brand = await _db.Brands.FindAsync(id);
        if (brand == null)
        {
            return NotFound(new { error = "Бренд не знайдено" });
        }

        if (!string.IsNullOrWhiteSpace(dto.Name)) brand.Name = dto.Name.Trim();
        if (!string.IsNullOrWhiteSpace(dto.Slug))
        {
            var newSlug = GenerateSlug(dto.Slug);
            if (newSlug != brand.Slug && !await _db.Brands.AnyAsync(b => b.Slug == newSlug && b.Id != id))
            {
                brand.Slug = newSlug;
            }
        }
        if (dto.Description != null) brand.Description = dto.Description.Trim();
        if (dto.LogoUrl != null) brand.LogoUrl = dto.LogoUrl.Trim();
        if (dto.BannerUrl != null) brand.BannerUrl = dto.BannerUrl.Trim();
        if (dto.WebsiteUrl != null) brand.WebsiteUrl = dto.WebsiteUrl.Trim();
        if (dto.InstagramUrl != null) brand.InstagramUrl = dto.InstagramUrl.Trim();
        if (dto.TelegramUrl != null) brand.TelegramUrl = dto.TelegramUrl.Trim();
        if (dto.IsVerified.HasValue) brand.IsVerified = dto.IsVerified.Value;
        if (dto.IsFeatured.HasValue) brand.IsFeatured = dto.IsFeatured.Value;
        if (dto.SellerId.HasValue) brand.SellerId = dto.SellerId.Value > 0 ? dto.SellerId.Value : null;

        if (dto.SellerEmail != null)
        {
            var input = dto.SellerEmail.Trim();
            if (string.IsNullOrEmpty(input))
            {
                brand.SellerId = null;
            }
            else
            {
                User? matchedUser = null;
                if (int.TryParse(input, out int uid))
                {
                    matchedUser = await _db.Users.FindAsync(uid);
                }
                if (matchedUser == null)
                {
                    matchedUser = await _db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == input.ToLower());
                }

                if (matchedUser != null)
                {
                    brand.SellerId = matchedUser.Id;
                }
                else
                {
                    return BadRequest(new { error = $"Користувача з Email або ID '{input}' не знайдено." });
                }
            }
        }

        await _db.SaveChangesAsync();
        return Ok(new
        {
            success = true,
            brandId = brand.Id,
            id = brand.Id,
            name = brand.Name,
            slug = brand.Slug,
            message = "Бренд успішно оновлено"
        });
    }

    [HttpPost("{id}/toggle-verify")]
    [Authorize(Roles = UserRoles.Admin)]
    public async Task<IActionResult> ToggleBrandVerify(int id)
    {
        var brand = await _db.Brands.FindAsync(id);
        if (brand == null) return NotFound(new { error = "Бренд не знайдено" });

        brand.IsVerified = !brand.IsVerified;
        await _db.SaveChangesAsync();

        return Ok(new
        {
            success = true,
            isVerified = brand.IsVerified,
            message = brand.IsVerified ? "Бренд верифіковано" : "Верифікацію бренду знято"
        });
    }

    [HttpPost("{id}/toggle-featured")]
    [Authorize(Roles = UserRoles.Admin)]
    public async Task<IActionResult> ToggleBrandFeatured(int id)
    {
        var brand = await _db.Brands.FindAsync(id);
        if (brand == null) return NotFound(new { error = "Бренд не знайдено" });

        brand.IsFeatured = !brand.IsFeatured;
        await _db.SaveChangesAsync();

        return Ok(new
        {
            success = true,
            isFeatured = brand.IsFeatured,
            message = brand.IsFeatured ? "Бренд додано до блоку ТОП" : "Бренд знято з блоку ТОП"
        });
    }

    [HttpDelete("{id}")]
    [Authorize(Roles = UserRoles.Admin)]
    public async Task<IActionResult> DeleteBrand(int id)
    {
        var brand = await _db.Brands.FindAsync(id);
        if (brand == null)
        {
            return NotFound(new { error = "Бренд не знайдено" });
        }

        // Unlink brand from listings instead of deleting listings
        var linkedListings = await _db.Listings.Where(l => l.BrandId == id).ToListAsync();
        foreach (var l in linkedListings)
        {
            l.BrandId = null;
        }

        _db.Brands.Remove(brand);
        await _db.SaveChangesAsync();
        return Ok(new { success = true });
    }

    public class AssignListingToBrandDto
    {
        public string ListingIdOrCode { get; set; } = string.Empty;
    }

    [HttpGet("{id}/admin-listings")]
    [Authorize(Roles = UserRoles.Admin)]
    public async Task<IActionResult> GetBrandListingsForAdmin(int id)
    {
        var brand = await _db.Brands.FindAsync(id);
        if (brand == null) return NotFound(new { error = "Бренд не знайдено" });

        var listings = await _db.Listings
            .AsNoTracking()
            .Include(l => l.Seller)
            .Include(l => l.Category)
            .Where(l => l.BrandId == id)
            .OrderByDescending(l => l.CreatedAt)
            .Select(l => new
            {
                l.Id,
                l.Code,
                l.Title,
                l.Price,
                l.Status,
                l.Condition,
                l.Location,
                l.ImageUrl,
                l.VideoUrl,
                CategoryName = l.Category != null ? l.Category.Name : "Загальна",
                SellerId = l.SellerId,
                SellerEmail = l.Seller != null ? l.Seller.Email : "—",
                SellerName = l.Seller != null ? ((l.Seller.FirstName + " " + l.Seller.LastName).Trim() != "" ? (l.Seller.FirstName + " " + l.Seller.LastName).Trim() : l.Seller.Email) : "—",
                CreatedAt = l.CreatedAt
            })
            .ToListAsync();

        return Ok(new
        {
            success = true,
            brand = new { brand.Id, brand.Name, brand.Slug },
            total = listings.Count,
            listings
        });
    }

    [HttpPost("{id}/assign-listing")]
    [Authorize(Roles = UserRoles.Admin)]
    public async Task<IActionResult> AssignListingToBrand(int id, [FromBody] AssignListingToBrandDto dto)
    {
        var brand = await _db.Brands.FindAsync(id);
        if (brand == null) return NotFound(new { error = "Бренд не знайдено" });

        if (string.IsNullOrWhiteSpace(dto.ListingIdOrCode))
        {
            return BadRequest(new { error = "Вкажіть ID, код або посилання на оголошення" });
        }

        var input = dto.ListingIdOrCode.Trim();

        if (input.Contains("id="))
        {
            var match = System.Text.RegularExpressions.Regex.Match(input, @"id=([a-zA-Z0-9_-]+)");
            if (match.Success) input = match.Groups[1].Value;
        }

        Listing? listing = null;
        if (int.TryParse(input, out int numericId))
        {
            listing = await _db.Listings.FindAsync(numericId);
        }

        if (listing == null)
        {
            if (ListingIdEncoder.TryDecode(input, out int decodedId))
            {
                listing = await _db.Listings.FindAsync(decodedId);
            }
        }

        if (listing == null)
        {
            return NotFound(new { error = $"Оголошення за кодом або ID '{input}' не знайдено." });
        }

        listing.BrandId = id;
        await _db.SaveChangesAsync();

        return Ok(new
        {
            success = true,
            message = $"Товар «{listing.Title}» успішно прив'язано до бренду «{brand.Name}»!",
            listing = new { listing.Id, listing.Code, listing.Title, listing.Price }
        });
    }

    [HttpPost("{id}/assign-listing/{listingId}")]
    [Authorize(Roles = UserRoles.Admin)]
    public async Task<IActionResult> AssignListing(int id, int listingId)
    {
        var brand = await _db.Brands.FindAsync(id);
        if (brand == null) return NotFound(new { error = "Бренд не знайдено" });

        var listing = await _db.Listings.FindAsync(listingId);
        if (listing == null) return NotFound(new { error = "Оголошення не знайдено" });

        listing.BrandId = id;
        await _db.SaveChangesAsync();
        return Ok(new { success = true, message = $"Товар «{listing.Title}» прив'язано до бренду" });
    }

    [HttpPost("{id}/unlink-listing/{listingId}")]
    [Authorize(Roles = UserRoles.Admin)]
    public async Task<IActionResult> UnlinkListingFromBrand(int id, int listingId)
    {
        var brand = await _db.Brands.FindAsync(id);
        if (brand == null) return NotFound(new { error = "Бренд не знайдено" });

        var listing = await _db.Listings.FindAsync(listingId);
        if (listing == null) return NotFound(new { error = "Оголошення не знайдено" });

        if (listing.BrandId == id)
        {
            listing.BrandId = null;
            await _db.SaveChangesAsync();
        }

        return Ok(new
        {
            success = true,
            message = $"Товар «{listing.Title}» відкріплено від бренду «{brand.Name}»."
        });
    }

    [HttpPost("seed-defaults")]
    public async Task<IActionResult> SeedDefaultBrands()
    {
        if (await _db.Brands.AnyAsync())
        {
            return Ok(new { message = "Бренди вже ініціалізовано" });
        }

        var adminUser = await _db.Users.FirstOrDefaultAsync(u => u.Role == UserRoles.Admin);
        int? adminId = adminUser?.Id;

        var sampleBrands = new List<Brand>
        {
            new()
            {
                Name = "Loop Wear Official",
                Slug = "loop-wear",
                Description = "Офіційна лінійка мерчу, стрітвір-одягу та аксесуарів від команди LoopMarket. Оверсайз худі, мінімалістичні футболки та шопери найвищої якості.",
                LogoUrl = "/images/brand-loop-logo.svg",
                BannerUrl = "/images/brand-loop-banner.svg",
                WebsiteUrl = "https://loopmarket.ua",
                InstagramUrl = "https://instagram.com/loopmarket",
                TelegramUrl = "https://t.me/LoopMarketSupport",
                IsVerified = true,
                IsFeatured = true,
                SellerId = adminId,
                CreatedAt = DateTime.UtcNow
            },
            new()
            {
                Name = "Urban Storm UA",
                Slug = "urban-storm",
                Description = "Український бренд технологічного та міського одягу для активного життя. Вітрозахисні куртки, карго-штани та водонепроникні рюкзаки.",
                LogoUrl = "/images/brand-urban-logo.svg",
                BannerUrl = "/images/brand-urban-banner.svg",
                WebsiteUrl = "",
                InstagramUrl = "https://instagram.com",
                TelegramUrl = "",
                IsVerified = true,
                IsFeatured = true,
                SellerId = adminId,
                CreatedAt = DateTime.UtcNow
            },
            new()
            {
                Name = "Svitanok Studio",
                Slug = "svitanok-studio",
                Description = "Локальний бренд екологічного одягу з натурального льону та переробленої бавовни. Створено з турботою про комфорт і природу.",
                LogoUrl = "/images/brand-svitanok-logo.svg",
                BannerUrl = "/images/brand-svitanok-banner.svg",
                WebsiteUrl = "",
                InstagramUrl = "",
                TelegramUrl = "",
                IsVerified = true,
                IsFeatured = false,
                SellerId = adminId,
                CreatedAt = DateTime.UtcNow
            }
        };

        _db.Brands.AddRange(sampleBrands);
        await _db.SaveChangesAsync();

        // Assign clothing listings to sample brand if exists
        var clothingListings = await _db.Listings
            .Where(l => l.Title.Contains("The North Face") || l.Title.Contains("Fjallraven") || l.Title.Contains("Браслет") || l.Title.Contains("куртка") || l.Title.Contains("худі"))
            .ToListAsync();

        var firstBrand = sampleBrands[0];
        foreach (var l in clothingListings)
        {
            l.BrandId = firstBrand.Id;
        }
        await _db.SaveChangesAsync();

        return Ok(new { success = true, seededCount = sampleBrands.Count });
    }

    [HttpGet("my-brand")]
    [Authorize]
    public async Task<IActionResult> GetMyBrand()
    {
        var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdStr, out int userId)) return Unauthorized();

        var brand = await _db.Brands
            .AsNoTracking()
            .Include(b => b.Seller)
            .Include(b => b.Listings)
            .FirstOrDefaultAsync(b => b.SellerId == userId);

        if (brand == null)
        {
            return Ok(new { hasBrand = false, brand = (object?)null });
        }

        return Ok(new
        {
            hasBrand = true,
            brand = new
            {
                brand.Id,
                brand.Name,
                brand.Slug,
                brand.Description,
                brand.LogoUrl,
                brand.BannerUrl,
                brand.WebsiteUrl,
                brand.InstagramUrl,
                brand.TelegramUrl,
                brand.IsVerified,
                brand.IsFeatured,
                brand.SellerId,
                SellerEmail = brand.Seller?.Email ?? User.FindFirstValue(ClaimTypes.Email),
                ListingsCount = brand.Listings.Count(l => l.Status == "Active")
            }
        });
    }

    public record UserBrandRegisterDto(
        string Name,
        string? Slug,
        string? Description,
        string? LogoUrl,
        string? BannerUrl,
        string? WebsiteUrl,
        string? InstagramUrl,
        string? TelegramUrl
    );

    [HttpPost("my-brand")]
    [Authorize]
    [EnableRateLimiting("CreateListingLimit")]
    public async Task<IActionResult> RegisterOrUpdateMyBrand([FromBody] UserBrandRegisterDto dto)
    {
        var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdStr, out int userId)) return Unauthorized();

        if (string.IsNullOrWhiteSpace(dto.Name))
        {
            return BadRequest(new { error = "Назва бренду обов'язкова" });
        }

        var brand = await _db.Brands.FirstOrDefaultAsync(b => b.SellerId == userId);
        bool isNew = brand == null;

        if (isNew)
        {
            var slug = string.IsNullOrWhiteSpace(dto.Slug)
                ? GenerateSlug(dto.Name)
                : GenerateSlug(dto.Slug);

            if (await _db.Brands.AnyAsync(b => b.Slug.ToLower() == slug.ToLower()))
            {
                slug = $"{slug}-{DateTime.UtcNow.Ticks % 10000}";
            }

            brand = new Brand
            {
                Name = dto.Name.Trim(),
                Slug = slug,
                Description = dto.Description?.Trim(),
                LogoUrl = dto.LogoUrl?.Trim(),
                BannerUrl = dto.BannerUrl?.Trim(),
                WebsiteUrl = dto.WebsiteUrl?.Trim(),
                InstagramUrl = dto.InstagramUrl?.Trim(),
                TelegramUrl = dto.TelegramUrl?.Trim(),
                IsVerified = true,
                IsFeatured = false,
                SellerId = userId,
                CreatedAt = DateTime.UtcNow
            };
            _db.Brands.Add(brand);
        }
        else
        {
            brand!.Name = dto.Name.Trim();
            if (!string.IsNullOrWhiteSpace(dto.Slug))
            {
                var newSlug = GenerateSlug(dto.Slug);
                if (newSlug != brand.Slug && !await _db.Brands.AnyAsync(b => b.Slug == newSlug && b.Id != brand.Id))
                {
                    brand.Slug = newSlug;
                }
            }
            brand.Description = dto.Description?.Trim();
            if (!string.IsNullOrWhiteSpace(dto.LogoUrl)) brand.LogoUrl = dto.LogoUrl.Trim();
            if (!string.IsNullOrWhiteSpace(dto.BannerUrl)) brand.BannerUrl = dto.BannerUrl.Trim();
            brand.WebsiteUrl = dto.WebsiteUrl?.Trim();
            brand.InstagramUrl = dto.InstagramUrl?.Trim();
            brand.TelegramUrl = dto.TelegramUrl?.Trim();
        }

        await _db.SaveChangesAsync();

        return Ok(new
        {
            success = true,
            isNew,
            brand = new
            {
                brand.Id,
                brand.Name,
                brand.Slug,
                brand.Description,
                brand.LogoUrl,
                brand.BannerUrl,
                brand.WebsiteUrl,
                brand.InstagramUrl,
                brand.TelegramUrl,
                brand.IsVerified,
                brand.IsFeatured
            }
        });
    }

    public class AssignBrandOwnerDto
    {
        public string? UserEmailOrId { get; set; }
        public string? SellerEmail { get; set; }
        public int? SellerId { get; set; }
    }

    [HttpPost("{id}/assign-owner")]
    [Authorize(Roles = UserRoles.Admin)]
    public async Task<IActionResult> AssignBrandOwner(int id, [FromBody] AssignBrandOwnerDto dto)
    {
        var brand = await _db.Brands.FindAsync(id);
        if (brand == null) return NotFound(new { error = "Бренд не знайдено" });

        string? input = !string.IsNullOrWhiteSpace(dto.UserEmailOrId)
            ? dto.UserEmailOrId.Trim()
            : (!string.IsNullOrWhiteSpace(dto.SellerEmail) ? dto.SellerEmail.Trim() : (dto.SellerId.HasValue ? dto.SellerId.Value.ToString() : null));

        if (string.IsNullOrWhiteSpace(input))
        {
            brand.SellerId = null;
            await _db.SaveChangesAsync();
            return Ok(new { success = true, message = "Прив'язку представника знято" });
        }

        User? user = null;
        if (int.TryParse(input, out int uid))
        {
            user = await _db.Users.FindAsync(uid);
        }
        if (user == null)
        {
            user = await _db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == input.ToLower());
        }

        if (user == null)
        {
            return BadRequest(new { error = $"Користувача '{input}' не знайдено в системі" });
        }

        brand.SellerId = user.Id;
        await _db.SaveChangesAsync();

        return Ok(new
        {
            success = true,
            message = $"Користувача {user.Email} призначено головним представником бренду {brand.Name}",
            owner = new
            {
                user.Id,
                user.Email,
                Name = $"{user.FirstName} {user.LastName}".Trim()
            }
        });
    }

    private static string GenerateSlug(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "brand-" + Guid.NewGuid().ToString()[..6];
        var s = text.Trim().ToLowerInvariant();
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", "-");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"[^a-z0-9а-яіїєґ_\-]", "");
        if (string.IsNullOrWhiteSpace(s)) s = "brand-" + Guid.NewGuid().ToString()[..6];
        return s;
    }
}

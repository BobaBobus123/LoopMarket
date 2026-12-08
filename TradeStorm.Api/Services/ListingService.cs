using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TradeStorm.Api.DTOs;
using TradeStorm.Api.Models;
using TradeStorm.Api.Repositories;

namespace TradeStorm.Api.Services;

public class ListingService : IListingService
{
    private readonly IListingRepository _listingRepository;
    private readonly TradeStorm.Api.Data.AppDbContext? _db;

    public ListingService(IListingRepository listingRepository, TradeStorm.Api.Data.AppDbContext? db = null)
    {
        _listingRepository = listingRepository;
        _db = db;
    }

    public async Task<(int TotalCount, IReadOnlyList<object> Items)> GetListingsAsync(
        string? search,
        int? categoryId,
        decimal? minPrice,
        decimal? maxPrice,
        string? condition,
        int? sellerId,
        string? status,
        string? sortBy,
        int? page,
        int? pageSize,
        bool includeDrafts = false)
    {
        return await _listingRepository.GetPagedListingsAsync(
            search, categoryId, minPrice, maxPrice, condition, sellerId, status, sortBy, page, pageSize, includeDrafts);
    }

    public async Task<Listing?> GetListingByIdAsync(int id)
    {
        return await _listingRepository.GetByIdWithDetailsAsync(id);
    }

    private static string? ResolveListingImageUrl(List<string>? imageUrls, string? videoUrl, int categoryId, string title)
    {
        var cleanUrls = imageUrls?
            .Where(u => !string.IsNullOrWhiteSpace(u) && !u.Contains("placeholder") && !u.Contains("no-photo"))
            .Select(u => u.Trim())
            .ToList();

        if (cleanUrls != null && cleanUrls.Count > 0)
        {
            return string.Join(";", cleanUrls);
        }

        if (!string.IsNullOrWhiteSpace(videoUrl))
        {
            var ytMatch = System.Text.RegularExpressions.Regex.Match(videoUrl, @"(?:youtu\.be\/|youtube\.com\/(?:embed\/|v\/|watch\?v=|watch\?.+&v=|shorts\/))([a-zA-Z0-9_\-]{11})");
            if (ytMatch.Success)
            {
                return $"https://img.youtube.com/vi/{ytMatch.Groups[1].Value}/hqdefault.jpg";
            }
            return null;
        }

        return (categoryId == 8 || title.Contains("Послуг")) ? "/images/placeholder-service.svg" : "/images/placeholder.svg";
    }

    public async Task<Listing> CreateListingAsync(int sellerId, CreateListingDto dto)
    {
        var video = InputSanitizer.SanitizeSafeUrl(dto.VideoUrl, allowRelative: true);
        var sanitizedImages = dto.ImageUrls?
            .Select(u => InputSanitizer.SanitizeSafeUrl(u, allowRelative: true))
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Select(u => u!)
            .ToList();
        var cleanTitle = InputSanitizer.SanitizePlainText(dto.Title);
        var cleanDesc = InputSanitizer.SanitizePlainText(dto.Description);
        var cleanCondition = InputSanitizer.SanitizePlainText(dto.Condition);
        var cleanLocation = InputSanitizer.SanitizePlainText(dto.Location);

        int? assignedBrandId = null;
        if (dto.BrandId.HasValue)
        {
            if (dto.BrandId.Value > 0 && _db != null)
            {
                bool ownsBrand = await _db.Brands.AsNoTracking()
                    .AnyAsync(b => b.Id == dto.BrandId.Value && b.SellerId == sellerId);
                assignedBrandId = ownsBrand ? dto.BrandId.Value : null;
            }
            else if (dto.BrandId.Value > 0 && _db == null)
            {
                assignedBrandId = dto.BrandId.Value;
            }
        }
        else if (_db != null)
        {
            var userBrand = await _db.Brands.AsNoTracking().FirstOrDefaultAsync(b => b.SellerId == sellerId);
            if (userBrand != null)
            {
                assignedBrandId = userBrand.Id;
            }
        }

        var listing = new Listing
        {
            Title = cleanTitle,
            Description = cleanDesc,
            Price = dto.Price,
            ImageUrl = ResolveListingImageUrl(sanitizedImages, video, dto.CategoryId, cleanTitle),
            VideoUrl = video,
            CategoryId = dto.CategoryId,
            Condition = string.IsNullOrWhiteSpace(cleanCondition) ? dto.Condition : cleanCondition,
            Location = string.IsNullOrWhiteSpace(cleanLocation) ? "Не вказано" : cleanLocation,
            IsShippingAvailable = dto.IsShippingAvailable,
            SellerId = sellerId,
            CreatedAt = DateTime.UtcNow,
            Status = "Active",
            BrandId = assignedBrandId
        };

        return await _listingRepository.AddAsync(listing);
    }

    public async Task<(bool Success, string? Error, Listing? Listing)> UpdateListingAsync(int listingId, int userId, UpdateListingDto dto, bool isAdmin = false)
    {
        var listing = await _listingRepository.GetByIdAsync(listingId);
        if (listing == null)
        {
            return (false, "Оголошення не знайдено", null);
        }

        if (listing.SellerId != userId && !isAdmin)
        {
            return (false, "Ви не маєте права редагувати чуже оголошення", null);
        }

        var video = dto.VideoUrl != null ? InputSanitizer.SanitizeSafeUrl(dto.VideoUrl, allowRelative: true) : listing.VideoUrl;
        var cleanTitle = InputSanitizer.SanitizePlainText(dto.Title);
        var cleanDesc = InputSanitizer.SanitizePlainText(dto.Description);
        var cleanCondition = InputSanitizer.SanitizePlainText(dto.Condition);
        var cleanLocation = InputSanitizer.SanitizePlainText(dto.Location);
        var sanitizedImages = dto.ImageUrls?
            .Select(u => InputSanitizer.SanitizeSafeUrl(u, allowRelative: true))
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Select(u => u!)
            .ToList();

        string? nextImageUrl = sanitizedImages != null
            ? ResolveListingImageUrl(sanitizedImages, video, dto.CategoryId, cleanTitle)
            : listing.ImageUrl;

        bool hasExplicitStatus = !string.IsNullOrWhiteSpace(dto.Status);
        string targetStatus = hasExplicitStatus ? dto.Status!.Trim() : listing.Status;

        // Чернетка з доданим медіа автоматично публікується, якщо інший статус явно не передано
        if (!hasExplicitStatus && string.Equals(listing.Status, "Draft", StringComparison.OrdinalIgnoreCase) && ListingMediaHelper.HasValidMediaRaw(nextImageUrl, video))
        {
            targetStatus = "Active";
        }

        if (!string.Equals(targetStatus, "Draft", StringComparison.OrdinalIgnoreCase) && !ListingMediaHelper.HasValidMediaRaw(nextImageUrl, video))
        {
            return (false, "MEDIA_REQUIRED:" + ListingMediaHelper.MediaRequiredMessage, null);
        }

        listing.Title = cleanTitle;
        listing.Description = cleanDesc;
        listing.Price = dto.Price;
        listing.CategoryId = dto.CategoryId;
        listing.Condition = string.IsNullOrWhiteSpace(cleanCondition) ? dto.Condition : cleanCondition;
        listing.Location = string.IsNullOrWhiteSpace(cleanLocation) ? "Не вказано" : cleanLocation;
        listing.IsShippingAvailable = dto.IsShippingAvailable;
        listing.VideoUrl = video;
        listing.ImageUrl = nextImageUrl;
        listing.Status = targetStatus;

        if (dto.IsFeatured.HasValue && isAdmin)
        {
            listing.IsFeatured = dto.IsFeatured.Value;
        }

        if (dto.BrandId.HasValue)
        {
            if (dto.BrandId.Value <= 0)
            {
                listing.BrandId = null;
            }
            else if (isAdmin || _db == null || await _db.Brands.AsNoTracking().AnyAsync(b => b.Id == dto.BrandId.Value && b.SellerId == userId))
            {
                listing.BrandId = dto.BrandId.Value;
            }
        }

        await _listingRepository.UpdateAsync(listing);
        return (true, null, listing);
    }

    public async Task<(bool Success, string? Error)> UpdateListingStatusAsync(int listingId, int userId, string status, bool isAdmin = false)
    {
        var listing = await _listingRepository.GetByIdAsync(listingId);
        if (listing == null)
        {
            return (false, "Оголошення не знайдено");
        }

        if (listing.SellerId != userId && !isAdmin)
        {
            return (false, "Ви не маєте права змінювати статус чужого оголошення");
        }

        var validStatuses = new[] { "Active", "Sold", "Reserved", "Draft" };
        if (!validStatuses.Contains(status))
        {
            return (false, "Неприпустимий статус. Дозволені: Active, Sold, Reserved, Draft");
        }

        if (!string.Equals(status, "Draft", StringComparison.OrdinalIgnoreCase) && !ListingMediaHelper.HasValidMediaRaw(listing.ImageUrl, listing.VideoUrl))
        {
            return (false, "MEDIA_REQUIRED:" + ListingMediaHelper.MediaRequiredMessage);
        }

        listing.Status = status;
        await _listingRepository.UpdateAsync(listing);
        return (true, null);
    }

    public async Task<(bool Success, string? Error)> DeleteListingAsync(int listingId, int userId, bool isAdmin = false)
    {
        var listing = await _listingRepository.GetByIdAsync(listingId);
        if (listing == null)
        {
            return (false, "Оголошення не знайдено");
        }

        if (listing.SellerId != userId && !isAdmin)
        {
            return (false, "Ви не можете видалити чуже оголошення");
        }

        await _listingRepository.DeleteAsync(listing);
        return (true, null);
    }
}

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace TradeStorm.Api.Models;

public class Brand
{
    public int Id { get; set; }

    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(100)]
    public string Slug { get; set; } = string.Empty;

    public string? Description { get; set; }
    public string? LogoUrl { get; set; }
    public string? BannerUrl { get; set; }
    public string? WebsiteUrl { get; set; }
    public string? InstagramUrl { get; set; }
    public string? TelegramUrl { get; set; }

    public bool IsVerified { get; set; } = true;
    public bool IsFeatured { get; set; } = true;

    public int? SellerId { get; set; }
    public User? Seller { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<Listing> Listings { get; set; } = new List<Listing>();
}

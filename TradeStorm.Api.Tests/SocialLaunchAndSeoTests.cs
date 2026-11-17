using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TradeStorm.Api.Controllers;
using TradeStorm.Api.Data;
using TradeStorm.Api.DTOs;
using TradeStorm.Api.Models;
using Xunit;

namespace TradeStorm.Api.Tests;

public class SocialLaunchAndSeoTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public SocialLaunchAndSeoTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private async Task<(int SellerId, int CategoryId)> EnsureUserAndCategoryAsync(AppDbContext db)
    {
        var category = await db.Categories.FirstOrDefaultAsync();
        if (category == null)
        {
            category = new Category { Name = "Електроніка", Icon = "phone" };
            db.Categories.Add(category);
            await db.SaveChangesAsync();
        }

        var seller = await db.Users.FirstOrDefaultAsync();
        if (seller == null)
        {
            seller = new User
            {
                Email = $"seller_{Guid.NewGuid():N}@loopmarket.com",
                PasswordHash = "hash123",
                FirstName = "Іван",
                LastName = "Франко"
            };
            db.Users.Add(seller);
            await db.SaveChangesAsync();
        }

        return (seller.Id, category.Id);
    }

    [Fact]
    public async Task Sitemap_ReturnsValidXmlWithListingsAndBrands()
    {
        var client = _factory.CreateClient();
        int listingId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var (sellerId, catId) = await EnsureUserAndCategoryAsync(db);

            var testListing = new Listing
            {
                Title = "SEO Тестовий Товар",
                Description = "Опис для перевірки карти сайту sitemap.xml",
                Price = 1200,
                Status = "Active",
                SellerId = sellerId,
                CategoryId = catId,
                CreatedAt = DateTime.UtcNow
            };
            db.Listings.Add(testListing);
            await db.SaveChangesAsync();
            listingId = testListing.Id;
        }

        var response = await client.GetAsync("/sitemap.xml");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("application/xml", response.Content.Headers.ContentType?.ToString() ?? "");

        var xmlContent = await response.Content.ReadAsStringAsync();
        Assert.Contains("<urlset", xmlContent);
        Assert.Contains("/brands.html", xmlContent);
        Assert.Contains("/services.html", xmlContent);
        Assert.Contains($"details.html?id=", xmlContent);
    }

    [Fact]
    public async Task RobotsTxt_ReturnsValidRobotsFilePointingToSitemap()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync("/robots.txt");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var content = await response.Content.ReadAsStringAsync();
        Assert.Contains("User-agent: *", content);
        Assert.Contains("Allow: /details.html", content);
        Assert.Contains("Disallow: /admin", content);
        Assert.Contains("Sitemap:", content);
        Assert.Contains("/sitemap.xml", content);
    }

    [Fact]
    public async Task DetailsHtml_WithListingId_InjectsOpenGraphAndTwitterTags()
    {
        var client = _factory.CreateClient();
        int listingId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var (sellerId, catId) = await EnsureUserAndCategoryAsync(db);

            var item = new Listing
            {
                Title = "Кросівки Nike Air Max 90",
                Description = "Оригінальні кросівки Nike у відмінному стані. Розмір 42. Купити з доставкою Новою Поштою.",
                Price = 3500,
                Status = "Active",
                SellerId = sellerId,
                CategoryId = catId,
                ImageUrl = "/uploads/nike_test.jpg",
                CreatedAt = DateTime.UtcNow
            };
            db.Listings.Add(item);
            await db.SaveChangesAsync();
            listingId = item.Id;
        }

        var response = await client.GetAsync($"/details.html?id={listingId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("<meta property=\"og:site_name\" content=\"LoopMarket\">", html);
        Assert.Contains("<meta property=\"og:type\" content=\"product\">", html);
        Assert.Contains("Кросівки Nike Air Max 90", html);
        Assert.Contains("3500", html);
        Assert.Contains("₴", html);
        Assert.Contains("<meta name=\"twitter:card\" content=\"summary_large_image\">", html);
        Assert.Contains("nike_test.jpg", html);
    }

    [Fact]
    public async Task BrandsHtml_WithBrandId_InjectsBrandOpenGraphTags()
    {
        var client = _factory.CreateClient();
        int brandId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var brand = new Brand
            {
                Name = "UrbanStyle Ukraine",
                Slug = "urban-style-ua",
                Description = "Український бренд вуличного одягу та худі оверсайз.",
                BannerUrl = "/images/brand-urban-banner.svg",
                LogoUrl = "/images/brand-urban-logo.svg",
                CreatedAt = DateTime.UtcNow,
                IsVerified = true,
                IsFeatured = true
            };
            db.Brands.Add(brand);
            await db.SaveChangesAsync();
            brandId = brand.Id;
        }

        var response = await client.GetAsync($"/brands.html?id={brandId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("<meta property=\"og:site_name\" content=\"LoopMarket\">", html);
        Assert.Contains("UrbanStyle Ukraine", html);
        Assert.Contains("Український бренд вуличного одягу", html);
        Assert.Contains("<meta name=\"twitter:card\" content=\"summary_large_image\">", html);
    }

    [Fact]
    public void SensitiveControllers_HaveRateLimitingAttributesConfigured()
    {
        var brandsAttr = typeof(BrandsController).GetCustomAttributes(typeof(EnableRateLimitingAttribute), true);
        Assert.NotEmpty(brandsAttr);

        var ordersAttr = typeof(OrdersController).GetCustomAttributes(typeof(EnableRateLimitingAttribute), true);
        Assert.NotEmpty(ordersAttr);

        var complaintsAttr = typeof(ComplaintsController).GetCustomAttributes(typeof(EnableRateLimitingAttribute), true);
        Assert.NotEmpty(complaintsAttr);

        var subsAttr = typeof(SubscriptionsController).GetCustomAttributes(typeof(EnableRateLimitingAttribute), true);
        Assert.NotEmpty(subsAttr);

        var deliveryAttr = typeof(DeliveryController).GetCustomAttributes(typeof(EnableRateLimitingAttribute), true);
        Assert.NotEmpty(deliveryAttr);
    }
}

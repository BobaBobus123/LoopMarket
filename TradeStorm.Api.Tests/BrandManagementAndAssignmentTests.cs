using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TradeStorm.Api.Data;
using TradeStorm.Api.DTOs;
using TradeStorm.Api.Controllers;
using TradeStorm.Api.Models;
using Xunit;

namespace TradeStorm.Api.Tests;

public class BrandManagementAndAssignmentTests : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task GetAllBrandsEndpointWorksCorrectly()
    {
        var client = _factory.CreateClient();
        var res = await client.GetAsync("/api/brands");
        res.EnsureSuccessStatusCode();
        var json = await res.Content.ReadAsStringAsync();
        Assert.Contains("brands", json);
    }

    private readonly CustomWebApplicationFactory _factory;

    public BrandManagementAndAssignmentTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private async Task<(HttpClient Client, string Token, User User)> CreateUserWithRoleAsync(string role = "User")
    {
        var client = _factory.CreateClient();
        var email = $"brand_test_{Guid.NewGuid():N}@loopmarket.com";
        var password = "SecurePassword123!";
        var phone = $"38097{Random.Shared.Next(1000000, 9999999)}";

        var regDto = new CreateUserDto
        {
            FirstName = "Бренд",
            LastName = "Тестер",
            Email = email,
            Password = password,
            PhoneNumber = phone
        };

        var regRes = await client.PostAsJsonAsync("/api/users", regDto);
        regRes.EnsureSuccessStatusCode();

        var regJson = await regRes.Content.ReadAsStringAsync();
        using var regDoc = JsonDocument.Parse(regJson);
        int createdId = regDoc.RootElement.GetProperty("id").GetInt32();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var u = await db.Users.FindAsync(createdId);
            if (u != null)
            {
                u.Role = role;
                await db.SaveChangesAsync();
            }
        }

        var loginRes = await client.PostAsJsonAsync("/api/users/login", new LoginDto
        {
            Email = email,
            Password = password
        });
        loginRes.EnsureSuccessStatusCode();

        var loginJson = await loginRes.Content.ReadAsStringAsync();
        using var loginDoc = JsonDocument.Parse(loginJson);
        string token = loginDoc.RootElement.GetProperty("token").GetString()!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var scopeUser = _factory.Services.CreateScope();
        var dbUser = scopeUser.ServiceProvider.GetRequiredService<AppDbContext>();
        var userEntity = await dbUser.Users.AsNoTracking().FirstAsync(x => x.Id == createdId);

        return (client, token, userEntity);
    }

    private async Task<int> EnsureCategoryExistsAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var cat = await db.Categories.FirstOrDefaultAsync();
        if (cat == null)
        {
            cat = new Category { Name = "Одяг", Icon = "shirt" };
            db.Categories.Add(cat);
            await db.SaveChangesAsync();
        }
        return cat.Id;
    }

    [Fact]
    public async Task UserCanRegisterAndManageBrandViaMyBrandEndpoint()
    {
        var (client, _, user) = await CreateUserWithRoleAsync("User");

        // 1. Initial state: user has no brand
        var getInitialRes = await client.GetAsync("/api/brands/my-brand");
        Assert.Equal(HttpStatusCode.OK, getInitialRes.StatusCode);
        var initialJson = await getInitialRes.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(initialJson))
        {
            Assert.False(doc.RootElement.GetProperty("hasBrand").GetBoolean());
        }

        // 2. User registers their brand
        var createBrandPayload = new
        {
            name = "Lemberg Wear Studio",
            description = "Авторський одяг зі Львова",
            instagramUrl = "https://instagram.com/lemberg_wear",
            websiteUrl = "https://lembergwear.ua"
        };
        var postRes = await client.PostAsJsonAsync("/api/brands/my-brand", createBrandPayload);
        Assert.Equal(HttpStatusCode.OK, postRes.StatusCode);

        // 3. GET /api/brands/my-brand now returns the brand
        var getAfterRes = await client.GetAsync("/api/brands/my-brand");
        Assert.Equal(HttpStatusCode.OK, getAfterRes.StatusCode);
        var afterJson = await getAfterRes.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(afterJson))
        {
            Assert.True(doc.RootElement.GetProperty("hasBrand").GetBoolean());
            var brand = doc.RootElement.GetProperty("brand");
            Assert.Equal("Lemberg Wear Studio", brand.GetProperty("name").GetString());
            Assert.Equal("lemberg-wear-studio", brand.GetProperty("slug").GetString());
            Assert.Equal(user.Id, brand.GetProperty("sellerId").GetInt32());
            Assert.Equal(user.Email, brand.GetProperty("sellerEmail").GetString());
        }

        // 4. Updating brand details
        var updatePayload = new
        {
            name = "Lemberg Wear Studio Updated",
            description = "Оновлений опис колекції",
            telegramUrl = "https://t.me/lemberg_wear"
        };
        var updateRes = await client.PostAsJsonAsync("/api/brands/my-brand", updatePayload);
        Assert.Equal(HttpStatusCode.OK, updateRes.StatusCode);

        var verifyRes = await client.GetAsync("/api/brands/my-brand");
        var verifyJson = await verifyRes.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(verifyJson))
        {
            var brand = doc.RootElement.GetProperty("brand");
            Assert.Equal("Lemberg Wear Studio Updated", brand.GetProperty("name").GetString());
            Assert.Equal("https://t.me/lemberg_wear", brand.GetProperty("telegramUrl").GetString());
        }
    }

    [Fact]
    public async Task AdminCanAssignAndUnassignBrandOwner()
    {
        var (adminClient, _, _) = await CreateUserWithRoleAsync("Admin");
        var (userClient, _, user) = await CreateUserWithRoleAsync("User");

        // 1. Admin creates a new brand without owner
        var createBrandPayload = new
        {
            name = $"Carpathian Wool {Guid.NewGuid():N}",
            description = "Теплий вовняний одяг",
            isVerified = true
        };
        var createRes = await adminClient.PostAsJsonAsync("/api/brands", createBrandPayload);
        createRes.EnsureSuccessStatusCode();

        var brandJson = await createRes.Content.ReadAsStringAsync();
        using var brandDoc = JsonDocument.Parse(brandJson);
        int brandId = brandDoc.RootElement.GetProperty("id").GetInt32();

        // User initially has no brand
        var userCheckRes = await userClient.GetAsync("/api/brands/my-brand");
        using (var doc = JsonDocument.Parse(await userCheckRes.Content.ReadAsStringAsync()))
        {
            Assert.False(doc.RootElement.GetProperty("hasBrand").GetBoolean());
        }

        // 2. Admin assigns user as the brand owner via Email
        var assignRes = await adminClient.PostAsJsonAsync($"/api/brands/{brandId}/assign-owner", new
        {
            sellerEmail = user.Email
        });
        Assert.Equal(HttpStatusCode.OK, assignRes.StatusCode);

        // 3. User now has this brand in their profile!
        var userHasBrandRes = await userClient.GetAsync("/api/brands/my-brand");
        using (var doc = JsonDocument.Parse(await userHasBrandRes.Content.ReadAsStringAsync()))
        {
            Assert.True(doc.RootElement.GetProperty("hasBrand").GetBoolean());
            var b = doc.RootElement.GetProperty("brand");
            Assert.Equal(brandId, b.GetProperty("id").GetInt32());
            Assert.Equal(user.Email, b.GetProperty("sellerEmail").GetString());
        }

        // 3.5 Admin toggles verification and featured status
        var toggleVerifyRes = await adminClient.PostAsync($"/api/brands/{brandId}/toggle-verify", null);
        Assert.Equal(HttpStatusCode.OK, toggleVerifyRes.StatusCode);
        using (var doc = JsonDocument.Parse(await toggleVerifyRes.Content.ReadAsStringAsync()))
        {
            Assert.False(doc.RootElement.GetProperty("isVerified").GetBoolean());
        }

        var toggleFeaturedRes = await adminClient.PostAsync($"/api/brands/{brandId}/toggle-featured", null);
        Assert.Equal(HttpStatusCode.OK, toggleFeaturedRes.StatusCode);
        using (var doc = JsonDocument.Parse(await toggleFeaturedRes.Content.ReadAsStringAsync()))
        {
            Assert.True(doc.RootElement.GetProperty("isFeatured").GetBoolean());
        }

        // 4. Admin unassigns user from the brand
        var unassignRes = await adminClient.PostAsJsonAsync($"/api/brands/{brandId}/assign-owner", new
        {
            sellerEmail = ""
        });
        Assert.Equal(HttpStatusCode.OK, unassignRes.StatusCode);

        // 5. User no longer has the brand
        var userLostBrandRes = await userClient.GetAsync("/api/brands/my-brand");
        using (var doc = JsonDocument.Parse(await userLostBrandRes.Content.ReadAsStringAsync()))
        {
            Assert.False(doc.RootElement.GetProperty("hasBrand").GetBoolean());
        }
    }

    [Fact]
    public async Task ListingCreationAutoLinksToUserBrandUnlessExplicitlyOptedOut()
    {
        var (client, _, _) = await CreateUserWithRoleAsync("User");
        int categoryId = await EnsureCategoryExistsAsync();

        // 1. User registers a brand
        var brandPayload = new
        {
            name = $"Nordic Craft {Guid.NewGuid():N}",
            description = "Скандинавський мінімалізм"
        };
        var brandRes = await client.PostAsJsonAsync("/api/brands/my-brand", brandPayload);
        brandRes.EnsureSuccessStatusCode();

        using var brandDoc = JsonDocument.Parse(await brandRes.Content.ReadAsStringAsync());
        int brandId = brandDoc.RootElement.GetProperty("brand").GetProperty("id").GetInt32();

        // 2. User creates a listing without passing brandId (auto-link)
        var createListing1 = new CreateListingDto
        {
            Title = "Теплий светр з вовни овець",
            Description = "Натуральна 100% шерсть ручного в'язання",
            Price = 2800,
            CategoryId = categoryId,
            ImageUrls = new System.Collections.Generic.List<string> { "/uploads/real-sweater-photo.jpg" }
        };
        var res1 = await client.PostAsJsonAsync("/api/listings", createListing1);
        res1.EnsureSuccessStatusCode();

        using var l1Doc = JsonDocument.Parse(await res1.Content.ReadAsStringAsync());
        int listing1Id = l1Doc.RootElement.GetProperty("id").GetInt32();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var listing1 = await db.Listings.FindAsync(listing1Id);
            Assert.NotNull(listing1);
            Assert.Equal(brandId, listing1!.BrandId);
        }

        // 3. User creates a listing opting out of brand (passing BrandId = 0)
        var createListing2 = new CreateListingDto
        {
            Title = "Особиста футболка (б/в)",
            Description = "Розпродаж особистого гардеробу",
            Price = 350,
            CategoryId = categoryId,
            BrandId = 0,
            ImageUrls = new System.Collections.Generic.List<string> { "/uploads/real-sweater-photo.jpg" }
        };
        var res2 = await client.PostAsJsonAsync("/api/listings", createListing2);
        res2.EnsureSuccessStatusCode();

        using var l2Doc = JsonDocument.Parse(await res2.Content.ReadAsStringAsync());
        int listing2Id = l2Doc.RootElement.GetProperty("id").GetInt32();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var listing2 = await db.Listings.FindAsync(listing2Id);
            Assert.NotNull(listing2);
            Assert.Null(listing2!.BrandId);
        }
    }

    [Fact]
    public async Task AdminCanManageBrandListingsAttachAndUnlink()
    {
        var (adminClient, _, _) = await CreateUserWithRoleAsync("Admin");
        var (userClient, _, _) = await CreateUserWithRoleAsync("User");
        int categoryId = await EnsureCategoryExistsAsync();

        // 1. Create Brand
        var brandPayload = new
        {
            name = $"Admin Brand Manage {Guid.NewGuid():N}",
            description = "Керування товарами бренду"
        };
        var createBrandRes = await adminClient.PostAsJsonAsync("/api/brands", brandPayload);
        createBrandRes.EnsureSuccessStatusCode();
        using var brandDoc = JsonDocument.Parse(await createBrandRes.Content.ReadAsStringAsync());
        int brandId = brandDoc.RootElement.GetProperty("id").GetInt32();

        // 2. Create Listing by User (not attached to this brand)
        var createListing = new CreateListingDto
        {
            Title = "Брендовий худі оверсайз",
            Description = "Якісний мерч з вишивкою",
            Price = 1600,
            CategoryId = categoryId,
            BrandId = 0,
            ImageUrls = new System.Collections.Generic.List<string> { "/uploads/hoodie.jpg" }
        };
        var listingRes = await userClient.PostAsJsonAsync("/api/listings", createListing);
        listingRes.EnsureSuccessStatusCode();
        using var listingDoc = JsonDocument.Parse(await listingRes.Content.ReadAsStringAsync());
        int listingId = listingDoc.RootElement.GetProperty("id").GetInt32();

        // 3. Admin checks brand listings -> should be empty
        var getListingsRes = await adminClient.GetAsync($"/api/brands/{brandId}/admin-listings");
        getListingsRes.EnsureSuccessStatusCode();
        using (var listDoc = JsonDocument.Parse(await getListingsRes.Content.ReadAsStringAsync()))
        {
            Assert.Equal(0, listDoc.RootElement.GetProperty("total").GetInt32());
            Assert.Empty(listDoc.RootElement.GetProperty("listings").EnumerateArray());
        }

        // 4. Admin attaches listing to brand by ID
        var assignRes = await adminClient.PostAsJsonAsync($"/api/brands/{brandId}/assign-listing", new
        {
            listingIdOrCode = listingId.ToString()
        });
        assignRes.EnsureSuccessStatusCode();

        // 5. Check admin-listings now has the listing
        var getListingsAfterRes = await adminClient.GetAsync($"/api/brands/{brandId}/admin-listings");
        getListingsAfterRes.EnsureSuccessStatusCode();
        using (var listDoc = JsonDocument.Parse(await getListingsAfterRes.Content.ReadAsStringAsync()))
        {
            Assert.Equal(1, listDoc.RootElement.GetProperty("total").GetInt32());
            var item = System.Linq.Enumerable.First(listDoc.RootElement.GetProperty("listings").EnumerateArray());
            Assert.Equal(listingId, item.GetProperty("id").GetInt32());
            Assert.Equal("Брендовий худі оверсайз", item.GetProperty("title").GetString());
        }

        // 6. Admin unlinks listing from brand
        var unlinkRes = await adminClient.PostAsync($"/api/brands/{brandId}/unlink-listing/{listingId}", null);
        unlinkRes.EnsureSuccessStatusCode();

        // 7. Verify in DB and via endpoint
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var listing = await db.Listings.FindAsync(listingId);
            Assert.NotNull(listing);
            Assert.Null(listing!.BrandId);
        }

        var getListingsFinalRes = await adminClient.GetAsync($"/api/brands/{brandId}/admin-listings");
        getListingsFinalRes.EnsureSuccessStatusCode();
        using (var listDoc = JsonDocument.Parse(await getListingsFinalRes.Content.ReadAsStringAsync()))
        {
            Assert.Equal(0, listDoc.RootElement.GetProperty("total").GetInt32());
        }
    }

    [Fact]
    public async Task SellerCannotAttachListingToAnotherUsersBrand_IdorProtection()
    {
        var (ownerClient, _, _) = await CreateUserWithRoleAsync(UserRoles.Seller);
        var (attackerClient, _, _) = await CreateUserWithRoleAsync(UserRoles.Seller);
        int categoryId = await EnsureCategoryExistsAsync();

        // 1. Власник створює бренд
        var brandRes = await ownerClient.PostAsJsonAsync("/api/brands/my-brand", new
        {
            name = $"Protected Brand {Guid.NewGuid():N}",
            description = "Офіційний бренд власника"
        });
        brandRes.EnsureSuccessStatusCode();
        using var brandDoc = JsonDocument.Parse(await brandRes.Content.ReadAsStringAsync());
        int foreignBrandId = brandDoc.RootElement.GetProperty("brand").GetProperty("id").GetInt32();

        // 2. Сторонній продавець намагається прикріпити своє оголошення до чужого бренду
        var listingRes = await attackerClient.PostAsJsonAsync("/api/listings", new CreateListingDto
        {
            Title = "Спроба прив'язки до чужого бренду",
            Description = "Тест захисту від IDOR / overposting",
            Price = 500,
            CategoryId = categoryId,
            BrandId = foreignBrandId,
            ImageUrls = new System.Collections.Generic.List<string> { "/uploads/test-idor.jpg" }
        });
        listingRes.EnsureSuccessStatusCode();

        using var listingDoc = JsonDocument.Parse(await listingRes.Content.ReadAsStringAsync());
        int listingId = listingDoc.RootElement.GetProperty("id").GetInt32();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var listing = await db.Listings.FindAsync(listingId);
        Assert.NotNull(listing);
        Assert.Null(listing!.BrandId);
    }
}

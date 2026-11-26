using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using TradeStorm.Api.Models;
using Xunit;

namespace TradeStorm.Api.Tests;

public class CategoriesIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public CategoriesIntegrationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GetCategories_ReturnsAllSeededCategoriesAndSubcategories()
    {
        // Arrange
        var client = _factory.CreateClient();

        // Act
        var response = await client.GetAsync("/api/categories");
        var flatResponse = await client.GetAsync("/api/categories/flat");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, flatResponse.StatusCode);
        var categories = await response.Content.ReadFromJsonAsync<List<Category>>();
        var flatCategories = await flatResponse.Content.ReadFromJsonAsync<List<Category>>();
        Assert.NotNull(categories);
        Assert.NotNull(flatCategories);
        Assert.Equal(16, categories.Count);
        Assert.Equal(94, flatCategories.Count);

        var nestedIds = categories
            .SelectMany(category => new[] { category.Id }.Concat(category.Subcategories.Select(subcategory => subcategory.Id)))
            .OrderBy(id => id);
        var flatIds = flatCategories.Select(category => category.Id).OrderBy(id => id);
        Assert.Equal(flatIds, nestedIds);
    }
}

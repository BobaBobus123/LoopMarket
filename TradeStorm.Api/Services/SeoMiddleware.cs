using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TradeStorm.Api.Data;

namespace TradeStorm.Api.Services;

/// <summary>
/// Серверний Middleware для генерації OpenGraph/Twitter Card мета-тегів (для ботів Telegram, Viber, Instagram, Facebook),
/// динамічного sitemap.xml для Google та динамічного robots.txt.
/// </summary>
public class SeoMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IWebHostEnvironment _env;
    private readonly IConfiguration _config;
    private readonly ILogger<SeoMiddleware> _logger;
    private static readonly ConcurrentDictionary<string, string> FileCache = new();

    public SeoMiddleware(RequestDelegate next, IWebHostEnvironment env, IConfiguration config, ILogger<SeoMiddleware> logger)
    {
        _next = next;
        _env = env;
        _config = config;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, IServiceProvider serviceProvider)
    {
        var path = context.Request.Path.Value ?? "";

        // 1. Динамічний sitemap.xml для пошукових систем Google / Bing
        if (path.Equals("/sitemap.xml", StringComparison.OrdinalIgnoreCase))
        {
            await HandleSitemapAsync(context, serviceProvider);
            return;
        }

        // 2. Динамічний robots.txt
        if (path.Equals("/robots.txt", StringComparison.OrdinalIgnoreCase))
        {
            await HandleRobotsTxtAsync(context);
            return;
        }

        // 3. OpenGraph SSR для сторінки товару (/details.html?id=... або ?code=...)
        if (path.Equals("/details.html", StringComparison.OrdinalIgnoreCase))
        {
            var rawId = context.Request.Query["id"].ToString();
            if (string.IsNullOrWhiteSpace(rawId))
                rawId = context.Request.Query["code"].ToString();

            if (!string.IsNullOrWhiteSpace(rawId))
            {
                var handled = await HandleDetailsOpenGraphAsync(context, serviceProvider, rawId.Trim());
                if (handled) return;
            }
        }

        // 4. OpenGraph SSR для сторінки бренду (/brands.html?id=... або ?slug=...)
        if (path.Equals("/brands.html", StringComparison.OrdinalIgnoreCase))
        {
            var rawId = context.Request.Query["id"].ToString();
            if (string.IsNullOrWhiteSpace(rawId))
                rawId = context.Request.Query["slug"].ToString();

            if (!string.IsNullOrWhiteSpace(rawId))
            {
                var handled = await HandleBrandOpenGraphAsync(context, serviceProvider, rawId.Trim());
                if (handled) return;
            }
        }

        await _next(context);
    }

    private string GetBaseUrl(HttpContext context)
    {
        var configured = _config["App:Domain"] ?? _config["PublicUrl"];
        if (!string.IsNullOrWhiteSpace(configured))
            return configured.TrimEnd('/');

        var host = context.Request.Host.Value;
        var scheme = context.Request.Scheme;

        // Враховуємо Forwarded Headers від Cloudflare / Reverse Proxy
        if (context.Request.Headers.TryGetValue("X-Forwarded-Proto", out var proto) && !string.IsNullOrWhiteSpace(proto))
            scheme = proto.ToString();

        return $"{scheme}://{host}";
    }

    private async Task<bool> HandleDetailsOpenGraphAsync(HttpContext context, IServiceProvider sp, string rawId)
    {
        try
        {
            using var scope = sp.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            int targetId;
            if (!ListingIdEncoder.TryDecode(rawId, out targetId))
            {
                if (!int.TryParse(rawId, out targetId)) return false;
            }

            var listing = await db.Listings
                .AsNoTracking()
                .Include(l => l.Category)
                .Include(l => l.Seller)
                .FirstOrDefaultAsync(l => l.Id == targetId);

            if (listing == null) return false;

            var webRoot = _env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot");
            var detailsPath = Path.Combine(webRoot, "details.html");
            if (!File.Exists(detailsPath)) return false;

            string html;
            if (!FileCache.TryGetValue(detailsPath, out html!) || _env.IsDevelopment())
            {
                html = await File.ReadAllTextAsync(detailsPath, Encoding.UTF8);
                FileCache[detailsPath] = html;
            }

            var baseUrl = GetBaseUrl(context);
            var title = WebUtility.HtmlEncode(listing.Title);
            var priceFormatted = listing.Price.ToString("N0", new System.Globalization.CultureInfo("uk-UA"));
            var pageTitle = $"{title} — {priceFormatted} ₴ | LoopMarket";

            // Очищення опису від спецсимволів для мета-тегу
            var rawDesc = listing.Description ?? "";
            rawDesc = Regex.Replace(rawDesc, "<.*?>", string.Empty);
            rawDesc = Regex.Replace(rawDesc, @"\s+", " ").Trim();
            if (rawDesc.Length > 200) rawDesc = rawDesc.Substring(0, 197) + "...";
            if (string.IsNullOrWhiteSpace(rawDesc))
                rawDesc = $"Оголошення «{listing.Title}» на платформі LoopMarket. Безпечна оплата, перевірений продавець, швидка доставка Новою Поштою.";

            var metaDesc = WebUtility.HtmlEncode(rawDesc);

            // Формування посилання на зображення
            string ogImage;
            if (!string.IsNullOrWhiteSpace(listing.ImageUrl))
            {
                ogImage = listing.ImageUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? listing.ImageUrl
                    : $"{baseUrl}/{listing.ImageUrl.TrimStart('/')}";
            }
            else
            {
                ogImage = $"{baseUrl}/images/loop-ad-banner.svg";
            }

            var canonicalUrl = $"{baseUrl}/details.html?id={(string.IsNullOrWhiteSpace(listing.Code) ? listing.Id.ToString() : listing.Code)}";

            var metaTagsBuilder = new StringBuilder();
            metaTagsBuilder.AppendLine($"    <title>{pageTitle}</title>");
            metaTagsBuilder.AppendLine($"    <meta name=\"description\" content=\"{metaDesc}\">");
            metaTagsBuilder.AppendLine($"    <link rel=\"canonical\" href=\"{canonicalUrl}\">");

            // OpenGraph / Telegram / Viber / Facebook / Instagram
            metaTagsBuilder.AppendLine("    <!-- Open Graph (Telegram, Viber, Facebook, Instagram) -->");
            metaTagsBuilder.AppendLine("    <meta property=\"og:type\" content=\"product\">");
            metaTagsBuilder.AppendLine("    <meta property=\"og:site_name\" content=\"LoopMarket\">");
            metaTagsBuilder.AppendLine($"    <meta property=\"og:title\" content=\"{pageTitle}\">");
            metaTagsBuilder.AppendLine($"    <meta property=\"og:description\" content=\"{metaDesc}\">");
            metaTagsBuilder.AppendLine($"    <meta property=\"og:url\" content=\"{canonicalUrl}\">");
            metaTagsBuilder.AppendLine($"    <meta property=\"og:image\" content=\"{ogImage}\">");
            metaTagsBuilder.AppendLine($"    <meta property=\"og:image:secure_url\" content=\"{ogImage}\">");
            metaTagsBuilder.AppendLine($"    <meta property=\"og:image:alt\" content=\"{title}\">");
            metaTagsBuilder.AppendLine($"    <meta property=\"product:price:amount\" content=\"{listing.Price:F0}\">");
            metaTagsBuilder.AppendLine("    <meta property=\"product:price:currency\" content=\"UAH\">");

            // Twitter Cards
            metaTagsBuilder.AppendLine("    <!-- Twitter Cards -->");
            metaTagsBuilder.AppendLine("    <meta name=\"twitter:card\" content=\"summary_large_image\">");
            metaTagsBuilder.AppendLine("    <meta name=\"twitter:site\" content=\"@LoopMarket\">");
            metaTagsBuilder.AppendLine($"    <meta name=\"twitter:title\" content=\"{pageTitle}\">");
            metaTagsBuilder.AppendLine($"    <meta name=\"twitter:description\" content=\"{metaDesc}\">");
            metaTagsBuilder.AppendLine($"    <meta name=\"twitter:image\" content=\"{ogImage}\">");

            // Заміна <title> або вставка перед </head>
            string modifiedHtml = html;
            modifiedHtml = Regex.Replace(modifiedHtml, @"<title>.*?</title>", string.Empty, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            modifiedHtml = Regex.Replace(modifiedHtml, @"<meta\s+name=[""']description[""'].*?>", string.Empty, RegexOptions.IgnoreCase);

            var headCloseIndex = modifiedHtml.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
            if (headCloseIndex != -1)
            {
                modifiedHtml = modifiedHtml.Insert(headCloseIndex, metaTagsBuilder.ToString() + "\n");
            }

            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers["Cache-Control"] = "no-cache, must-revalidate";
            await context.Response.WriteAsync(modifiedHtml, Encoding.UTF8);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Помилка формування OpenGraph для оголошення {RawId}", rawId);
            return false;
        }
    }

    private async Task<bool> HandleBrandOpenGraphAsync(HttpContext context, IServiceProvider sp, string rawId)
    {
        try
        {
            using var scope = sp.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            int numId = 0;
            bool isNum = int.TryParse(rawId, out numId);

            var brand = await db.Brands
                .AsNoTracking()
                .FirstOrDefaultAsync(b => (isNum && b.Id == numId) || b.Slug == rawId);

            if (brand == null) return false;

            var webRoot = _env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot");
            var brandsPath = Path.Combine(webRoot, "brands.html");
            if (!File.Exists(brandsPath)) return false;

            string html;
            if (!FileCache.TryGetValue(brandsPath, out html!) || _env.IsDevelopment())
            {
                html = await File.ReadAllTextAsync(brandsPath, Encoding.UTF8);
                FileCache[brandsPath] = html;
            }

            var baseUrl = GetBaseUrl(context);
            var brandName = WebUtility.HtmlEncode(brand.Name);
            var pageTitle = $"Бренд {brandName} — Офіційний магазин одягу | LoopMarket";

            var rawDesc = brand.Description ?? "";
            rawDesc = Regex.Replace(rawDesc, "<.*?>", string.Empty);
            rawDesc = Regex.Replace(rawDesc, @"\s+", " ").Trim();
            if (rawDesc.Length > 200) rawDesc = rawDesc.Substring(0, 197) + "...";
            if (string.IsNullOrWhiteSpace(rawDesc))
                rawDesc = $"Офіційний магазин бренду {brand.Name} на LoopMarket. Перегляньте фірмовий одяг, взуття та аксесуари з безпечною оплатою та доставкою.";

            var metaDesc = WebUtility.HtmlEncode(rawDesc);

            string ogImage;
            var chosenImg = !string.IsNullOrWhiteSpace(brand.BannerUrl) ? brand.BannerUrl : brand.LogoUrl;
            if (!string.IsNullOrWhiteSpace(chosenImg))
            {
                ogImage = chosenImg.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? chosenImg
                    : $"{baseUrl}/{chosenImg.TrimStart('/')}";
            }
            else
            {
                ogImage = $"{baseUrl}/images/brand-loop-banner.svg";
            }

            var canonicalUrl = $"{baseUrl}/brands.html?id={(string.IsNullOrWhiteSpace(brand.Slug) ? brand.Id.ToString() : brand.Slug)}";

            var metaTagsBuilder = new StringBuilder();
            metaTagsBuilder.AppendLine($"    <title>{pageTitle}</title>");
            metaTagsBuilder.AppendLine($"    <meta name=\"description\" content=\"{metaDesc}\">");
            metaTagsBuilder.AppendLine($"    <link rel=\"canonical\" href=\"{canonicalUrl}\">");

            metaTagsBuilder.AppendLine("    <!-- Open Graph (Telegram, Viber, Facebook, Instagram) -->");
            metaTagsBuilder.AppendLine("    <meta property=\"og:type\" content=\"profile\">");
            metaTagsBuilder.AppendLine("    <meta property=\"og:site_name\" content=\"LoopMarket\">");
            metaTagsBuilder.AppendLine($"    <meta property=\"og:title\" content=\"{pageTitle}\">");
            metaTagsBuilder.AppendLine($"    <meta property=\"og:description\" content=\"{metaDesc}\">");
            metaTagsBuilder.AppendLine($"    <meta property=\"og:url\" content=\"{canonicalUrl}\">");
            metaTagsBuilder.AppendLine($"    <meta property=\"og:image\" content=\"{ogImage}\">");
            metaTagsBuilder.AppendLine($"    <meta property=\"og:image:secure_url\" content=\"{ogImage}\">");

            metaTagsBuilder.AppendLine("    <!-- Twitter Cards -->");
            metaTagsBuilder.AppendLine("    <meta name=\"twitter:card\" content=\"summary_large_image\">");
            metaTagsBuilder.AppendLine("    <meta name=\"twitter:site\" content=\"@LoopMarket\">");
            metaTagsBuilder.AppendLine($"    <meta name=\"twitter:title\" content=\"{pageTitle}\">");
            metaTagsBuilder.AppendLine($"    <meta name=\"twitter:description\" content=\"{metaDesc}\">");
            metaTagsBuilder.AppendLine($"    <meta name=\"twitter:image\" content=\"{ogImage}\">");

            string modifiedHtml = html;
            modifiedHtml = Regex.Replace(modifiedHtml, @"<title>.*?</title>", string.Empty, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            modifiedHtml = Regex.Replace(modifiedHtml, @"<meta\s+name=[""']description[""'].*?>", string.Empty, RegexOptions.IgnoreCase);

            var headCloseIndex = modifiedHtml.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
            if (headCloseIndex != -1)
            {
                modifiedHtml = modifiedHtml.Insert(headCloseIndex, metaTagsBuilder.ToString() + "\n");
            }

            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers["Cache-Control"] = "no-cache, must-revalidate";
            await context.Response.WriteAsync(modifiedHtml, Encoding.UTF8);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Помилка формування OpenGraph для бренду {RawId}", rawId);
            return false;
        }
    }

    private async Task HandleSitemapAsync(HttpContext context, IServiceProvider sp)
    {
        try
        {
            using var scope = sp.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var baseUrl = GetBaseUrl(context);
            XNamespace ns = "http://www.sitemaps.org/schemas/sitemap/0.9";
            XNamespace imageNs = "http://www.google.com/schemas/sitemap-image/1.1";

            var root = new XElement(ns + "urlset",
                new XAttribute(XNamespace.Xmlns + "image", imageNs.NamespaceName));

            void AddUrl(string path, string priority, string changeFreq, DateTime lastMod)
            {
                root.Add(new XElement(ns + "url",
                    new XElement(ns + "loc", $"{baseUrl}{path}"),
                    new XElement(ns + "lastmod", lastMod.ToString("yyyy-MM-dd")),
                    new XElement(ns + "changefreq", changeFreq),
                    new XElement(ns + "priority", priority)
                ));
            }

            var now = DateTime.UtcNow;

            // 1. Головні сторінки сервісу
            AddUrl("/", "1.0", "daily", now);
            AddUrl("/brands.html", "0.95", "daily", now);
            AddUrl("/services.html", "0.85", "daily", now);
            AddUrl("/safety.html", "0.6", "weekly", now);
            AddUrl("/about.html", "0.5", "monthly", now);

            // 2. Активні оголошення товарів та послуг
            var listings = await db.Listings
                .AsNoTracking()
                .Where(l => l.Status == "Active")
                .OrderByDescending(l => l.CreatedAt)
                .Take(50000)
                .Select(l => new { l.Id, l.Code, l.CreatedAt, l.Title, l.ImageUrl })
                .ToListAsync();

            foreach (var item in listings)
            {
                var idParam = !string.IsNullOrWhiteSpace(item.Code) ? item.Code : item.Id.ToString();
                var urlElem = new XElement(ns + "url",
                    new XElement(ns + "loc", $"{baseUrl}/details.html?id={idParam}"),
                    new XElement(ns + "lastmod", item.CreatedAt.ToString("yyyy-MM-dd")),
                    new XElement(ns + "changefreq", "daily"),
                    new XElement(ns + "priority", "0.8")
                );

                if (!string.IsNullOrWhiteSpace(item.ImageUrl))
                {
                    var imgUrl = item.ImageUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? item.ImageUrl
                        : $"{baseUrl}/{item.ImageUrl.TrimStart('/')}";

                    urlElem.Add(new XElement(imageNs + "image",
                        new XElement(imageNs + "loc", imgUrl),
                        new XElement(imageNs + "title", item.Title ?? "Товар на LoopMarket")
                    ));
                }

                root.Add(urlElem);
            }

            // 3. Бренди
            var brands = await db.Brands
                .AsNoTracking()
                .OrderByDescending(b => b.IsFeatured)
                .Select(b => new { b.Id, b.Slug, b.CreatedAt, b.Name, b.LogoUrl, b.BannerUrl })
                .ToListAsync();

            foreach (var b in brands)
            {
                var brandParam = !string.IsNullOrWhiteSpace(b.Slug) ? b.Slug : b.Id.ToString();
                var brandUrl = new XElement(ns + "url",
                    new XElement(ns + "loc", $"{baseUrl}/brands.html?id={brandParam}"),
                    new XElement(ns + "lastmod", b.CreatedAt.ToString("yyyy-MM-dd")),
                    new XElement(ns + "changefreq", "weekly"),
                    new XElement(ns + "priority", "0.9")
                );

                var brandImg = !string.IsNullOrWhiteSpace(b.BannerUrl) ? b.BannerUrl : b.LogoUrl;
                if (!string.IsNullOrWhiteSpace(brandImg))
                {
                    var fullImg = brandImg.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? brandImg
                        : $"{baseUrl}/{brandImg.TrimStart('/')}";

                    brandUrl.Add(new XElement(imageNs + "image",
                        new XElement(imageNs + "loc", fullImg),
                        new XElement(imageNs + "title", $"Бренд {b.Name}")
                    ));
                }

                root.Add(brandUrl);
            }

            var doc = new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
            context.Response.ContentType = "application/xml; charset=utf-8";
            context.Response.Headers["Cache-Control"] = "public, max-age=3600"; // кеш на 1 годину

            await using var writer = new StreamWriter(context.Response.Body, Encoding.UTF8);
            await doc.SaveAsync(writer, SaveOptions.None, context.RequestAborted);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Помилка формування sitemap.xml");
            context.Response.StatusCode = 500;
        }
    }

    private async Task HandleRobotsTxtAsync(HttpContext context)
    {
        var baseUrl = GetBaseUrl(context);
        var robotsContent = $@"User-agent: *
Allow: /
Allow: /details.html
Allow: /brands.html
Allow: /services.html
Allow: /safety.html
Allow: /about.html
Disallow: /admin.html
Disallow: /admin
Disallow: /api/admin/
Disallow: /profile.html
Disallow: /chat.html
Disallow: /create.html
Disallow: /login.html
Disallow: /register.html

Sitemap: {baseUrl}/sitemap.xml
";
        context.Response.ContentType = "text/plain; charset=utf-8";
        context.Response.Headers["Cache-Control"] = "public, max-age=86400";
        await context.Response.WriteAsync(robotsContent, Encoding.UTF8);
    }
}

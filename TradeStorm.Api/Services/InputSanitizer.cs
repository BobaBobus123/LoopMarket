using System;
using System.Text.RegularExpressions;

namespace TradeStorm.Api.Services;

public static class InputSanitizer
{
    private static readonly Regex HtmlTagRegex = new(@"<[^>]*>", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex ScriptBlockRegex = new(@"<(script|style|iframe|object|embed|svg)[^>]*>.*?</\1>", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly Regex DangerousSchemeRegex = new(@"(?i)\b(?:javascript|vbscript|data\s*:\s*text/html)\s*:", RegexOptions.Compiled);
    private static readonly Regex ControlCharsRegex = new(@"[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]", RegexOptions.Compiled);

    /// <summary>
    /// Очищає текстові поля від HTML-тегів, скриптів та керуючих символів (Defense-in-Depth проти Stored XSS).
    /// </summary>
    public static string SanitizePlainText(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;

        var result = ControlCharsRegex.Replace(input, string.Empty);
        result = ScriptBlockRegex.Replace(result, string.Empty);
        result = HtmlTagRegex.Replace(result, string.Empty);
        result = DangerousSchemeRegex.Replace(result, string.Empty);
        // Прибираємо поодинокі незакриті кутові дужки, які можуть формувати розбитий тег
        result = result.Replace("<", string.Empty).Replace(">", string.Empty);

        return result.Trim();
    }

    /// <summary>
    /// Перевіряє URL на безпечну схему (лише відносний шлях '/' або http/https).
    /// </summary>
    public static string? SanitizeSafeUrl(string? url, bool allowRelative = true)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var trimmed = ControlCharsRegex.Replace(url, string.Empty).Trim();

        if (allowRelative && trimmed.StartsWith("/", StringComparison.Ordinal) && !trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            if (trimmed.Contains('<') || trimmed.Contains('>') || trimmed.Contains('"') || trimmed.Contains('\''))
                return null;
            return trimmed;
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
            (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)))
        {
            return uri.AbsoluteUri;
        }

        return null;
    }

    /// <summary>
    /// Перевіряє URL або data:image/* для аватара (блокує SVG та javascript:/data:text/html).
    /// </summary>
    public static string? SanitizeAvatarUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var trimmed = ControlCharsRegex.Replace(url, string.Empty).Trim();

        if (trimmed.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            if (Regex.IsMatch(trimmed, @"^data:image/(jpeg|jpg|png|webp|gif);base64,[^<>""'`\s]+$", RegexOptions.IgnoreCase))
            {
                return trimmed;
            }
            return null;
        }

        return SanitizeSafeUrl(trimmed, allowRelative: true);
    }
}

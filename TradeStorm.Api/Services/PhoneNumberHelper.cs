namespace TradeStorm.Api.Services;

/// <summary>
/// Normalizes stored and displayed phone numbers so they always follow the canonical E.164 format (+380XXXXXXXXX for Ukraine).
/// Correctly handles partial input without +38 (e.g. 0971234567, 971234567, 80971234567).
/// </summary>
public static class PhoneNumberHelper
{
    public static string? Normalize(string? raw)
    {
        if (raw == null) return null;
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

        var trimmed = raw.Trim();
        var digits = new string(trimmed.Where(char.IsDigit).ToArray());

        if (string.IsNullOrEmpty(digits))
        {
            var withoutPlus = trimmed.TrimStart('+').Trim();
            return string.IsNullOrEmpty(withoutPlus) ? trimmed : "+" + withoutPlus;
        }

        // 1. Ukrainian 9-digit format: 971234567 -> +380971234567
        if (digits.Length == 9)
        {
            return "+380" + digits;
        }

        // 2. Ukrainian 10-digit format starting with 0: 0971234567 -> +380971234567
        if (digits.Length == 10 && digits.StartsWith("0"))
        {
            return "+38" + digits; // "+38" + "0971234567" = "+380971234567"
        }

        // 3. Ukrainian 11-digit legacy format starting with 80: 80971234567 -> +380971234567
        if (digits.Length == 11 && digits.StartsWith("80"))
        {
            return "+3" + digits; // "+3" + "80971234567" = "+380971234567"
        }

        // 4. Ukrainian 12-digit format starting with 380: 380971234567 -> +380971234567
        if (digits.Length == 12 && digits.StartsWith("380"))
        {
            return "+" + digits;
        }

        // 5. Any other number with at least 7 digits: keep single leading '+'
        if (digits.Length >= 7)
        {
            return "+" + digits;
        }

        var fallback = trimmed.TrimStart('+').Trim();
        return string.IsNullOrEmpty(fallback) ? trimmed : "+" + fallback;
    }

    /// <summary>
    /// Extracts the last 9 digits of a phone number (e.g., 971234567 for +380971234567 or 0971234567).
    /// </summary>
    public static string ExtractLast9Digits(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return string.Empty;
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        return digits.Length >= 9 ? digits[^9..] : digits;
    }

    /// <summary>
    /// Checks whether two phone representations refer to the same number (matching either normalized string or last 9 digits).
    /// </summary>
    public static bool IsSamePhone(string? phone1, string? phone2)
    {
        if (string.IsNullOrWhiteSpace(phone1) || string.IsNullOrWhiteSpace(phone2)) return false;
        var n1 = Normalize(phone1);
        var n2 = Normalize(phone2);
        if (n1 == n2) return true;
        var l1 = ExtractLast9Digits(phone1);
        var l2 = ExtractLast9Digits(phone2);
        return l1.Length == 9 && l1 == l2;
    }

    /// <summary>
    /// Checks if a string looks like a Ukrainian phone number candidate (written in text).
    /// </summary>
    public static bool LooksLikeUkrainianPhone(string? raw, out string? normalizedPhone)
    {
        normalizedPhone = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var trimmed = raw.Trim();
        var digits = new string(trimmed.Where(char.IsDigit).ToArray());
        if (digits.Length < 9 || digits.Length > 12) return false;

        // Check UA prefixes
        if (digits.Length == 9 ||
            (digits.Length == 10 && digits.StartsWith("0")) ||
            (digits.Length == 11 && digits.StartsWith("80")) ||
            (digits.Length == 12 && digits.StartsWith("380")))
        {
            normalizedPhone = Normalize(trimmed);
            return true;
        }

        return false;
    }
}

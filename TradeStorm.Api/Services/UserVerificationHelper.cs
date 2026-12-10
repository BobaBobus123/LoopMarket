using System;
using TradeStorm.Api.Models;

namespace TradeStorm.Api.Services;

/// <summary>
/// Єдине джерело правди для статусів верифікації користувача (Email + реальний телефон через Telegram).
/// </summary>
public static class UserVerificationHelper
{
    public static bool IsPlaceholderEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return true;
        var normalized = email.Trim().ToLowerInvariant();
        if (normalized.EndsWith("@t.me", StringComparison.OrdinalIgnoreCase)) return true;
        if (normalized.StartsWith("tg_", StringComparison.OrdinalIgnoreCase) &&
            normalized.EndsWith("@loopmarket.ua", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return false;
    }

    public static bool HasRealPhone(User? user)
    {
        if (user == null) return false;
        var normalized = PhoneNumberHelper.Normalize(user.PhoneNumber);
        return !string.IsNullOrWhiteSpace(normalized) && normalized.Length >= 10;
    }

    public static bool HasVerifiedEmail(User? user)
    {
        return user != null && user.IsEmailVerified && !IsPlaceholderEmail(user.Email);
    }

    public static bool HasVerifiedPhone(User? user)
    {
        return user != null && user.IsPhoneVerified && user.TelegramChatId != 0 && HasRealPhone(user);
    }

    public static bool HasAnyVerification(User? user)
    {
        return user != null && (user.Role == UserRoles.Admin || HasVerifiedEmail(user) || HasVerifiedPhone(user));
    }

    public static bool IsFullyVerified(User? user)
    {
        return user != null && (user.Role == UserRoles.Admin || (HasVerifiedEmail(user) && HasVerifiedPhone(user)));
    }

    public static string GetVerificationStage(User? user)
    {
        if (IsFullyVerified(user)) return "full";
        if (HasAnyVerification(user)) return "partial";
        return "none";
    }
}

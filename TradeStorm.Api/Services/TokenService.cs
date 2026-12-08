using System;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using TradeStorm.Api.Models;

namespace TradeStorm.Api.Services;

public class TokenService : ITokenService
{
    private readonly IConfiguration _config;

    public TokenService(IConfiguration config)
    {
        _config = config;
    }

    private string ResolveJwtKey()
    {
        var jwtKey = _config["Jwt:Key"];
        if (!string.IsNullOrWhiteSpace(jwtKey) && !jwtKey.Contains("YOUR_", StringComparison.OrdinalIgnoreCase))
        {
            return jwtKey;
        }

        var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        var isTestOrDev = AppDomain.CurrentDomain.FriendlyName.Contains("testhost", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(environment, "Testing", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(environment, "Development", StringComparison.OrdinalIgnoreCase);

        if (isTestOrDev)
        {
            return "LoopMarket-Testing-Only-Key-Not-For-Production-2026!";
        }

        throw new InvalidOperationException("Jwt:Key must be configured in production environment.");
    }

    public string GenerateAccessToken(User user)
    {
        var jwtKey = ResolveJwtKey();
        var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));
        var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Name, $"{user.FirstName} {user.LastName}"),
            new Claim(ClaimTypes.Role, string.IsNullOrWhiteSpace(user.Role) ? UserRoles.Buyer : user.Role)
        };

        var token = new JwtSecurityToken(
            issuer: _config["Jwt:Issuer"] ?? "LoopMarketApi",
            audience: _config["Jwt:Audience"] ?? "LoopMarketUsers",
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(60),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public string GenerateRefreshToken()
    {
        var randomNumber = new byte[64];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(randomNumber);
        return Convert.ToBase64String(randomNumber);
    }

    public ClaimsPrincipal? GetPrincipalFromExpiredToken(string token)
    {
        var jwtKey = _config["Jwt:Key"];
        if (string.IsNullOrWhiteSpace(jwtKey) || jwtKey.Contains("YOUR_", StringComparison.OrdinalIgnoreCase))
        {
            jwtKey = string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), "Testing", StringComparison.OrdinalIgnoreCase) ||
                     AppDomain.CurrentDomain.FriendlyName.Contains("testhost", StringComparison.OrdinalIgnoreCase)
                ? "LoopMarket-Testing-Only-Key-Not-For-Production-2026!"
                : null;
            if (jwtKey == null) return null;
        }
        var tokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = _config["Jwt:Issuer"] ?? "LoopMarketApi",
            ValidAudience = _config["Jwt:Audience"] ?? "LoopMarketUsers",
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            ValidateLifetime = false // Для оновлення токена час дії ігноруємо
        };

        var tokenHandler = new JwtSecurityTokenHandler();
        try
        {
            var principal = tokenHandler.ValidateToken(token, tokenValidationParameters, out var securityToken);
            if (securityToken is not JwtSecurityToken jwtSecurityToken ||
                !jwtSecurityToken.Header.Alg.Equals(SecurityAlgorithms.HmacSha256, StringComparison.InvariantCultureIgnoreCase))
            {
                return null;
            }
            return principal;
        }
        catch
        {
            return null;
        }
    }
}

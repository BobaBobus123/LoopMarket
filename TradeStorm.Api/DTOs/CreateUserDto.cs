using System.ComponentModel.DataAnnotations;

namespace TradeStorm.Api.DTOs;

public class CreateUserDto
{
    [Required(ErrorMessage = "Ім'я є обов'язковим")]
    [StringLength(60, MinimumLength = 2, ErrorMessage = "Ім'я має містити від 2 до 60 символів")]
    public string FirstName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Прізвище є обов'язковим")]
    [StringLength(60, MinimumLength = 1, ErrorMessage = "Прізвище не може перевищувати 60 символів")]
    public string LastName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Email є обов'язковим")]
    [EmailAddress(ErrorMessage = "Некоректний формат Email")]
    [MaxLength(150, ErrorMessage = "Email не може перевищувати 150 символів")]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = "Номер телефону є обов'язковим")]
    [MaxLength(25, ErrorMessage = "Номер телефону занадто довгий")]
    public string PhoneNumber { get; set; } = string.Empty;

    [Required(ErrorMessage = "Пароль є обов'язковим")]
    [StringLength(128, MinimumLength = 6, ErrorMessage = "Пароль має містити щонайменше 6 символів")]
    public string Password { get; set; } = string.Empty;

    // BotShield anti-bot protection
    public string? HoneypotTrap { get; set; }
    public string? CaptchaToken { get; set; }
    public string? CaptchaAnswer { get; set; }
}
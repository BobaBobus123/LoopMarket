using System.ComponentModel.DataAnnotations;

namespace TradeStorm.Api.DTOs;

public class UpdateProfileDto
{
    [StringLength(60, ErrorMessage = "Ім'я не може перевищувати 60 символів")]
    public string? FirstName { get; set; }

    [StringLength(60, ErrorMessage = "Прізвище не може перевищувати 60 символів")]
    public string? LastName { get; set; }

    [MaxLength(25, ErrorMessage = "Номер телефону занадто довгий")]
    public string? PhoneNumber { get; set; }

    [MaxLength(500, ErrorMessage = "Опис профілю не може перевищувати 500 символів")]
    public string? Bio { get; set; }

    [MaxLength(2000000, ErrorMessage = "Аватар перевищує допустимий розмір")]
    public string? AvatarUrl { get; set; }

    public bool? ReceiveTelegramNotifications { get; set; }
}

public class AvatarDto
{
    [Required(ErrorMessage = "Посилання або дані аватара є обов'язковими")]
    [MaxLength(2000000, ErrorMessage = "Аватар перевищує допустимий розмір")]
    public string AvatarUrl { get; set; } = string.Empty;
}

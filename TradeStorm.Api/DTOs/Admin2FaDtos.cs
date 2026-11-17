using System.ComponentModel.DataAnnotations;

namespace TradeStorm.Api.DTOs;

public class Admin2FaVerifyDto
{
    [Required(ErrorMessage = "Токен сесії обов'язковий")]
    public string SessionToken { get; set; } = string.Empty;

    [Required(ErrorMessage = "Код обов'язковий")]
    [StringLength(6, MinimumLength = 6, ErrorMessage = "Код має містити рівно 6 цифр")]
    public string Code { get; set; } = string.Empty;
}

public class Admin2FaResendDto
{
    [Required(ErrorMessage = "Токен сесії обов'язковий")]
    public string SessionToken { get; set; } = string.Empty;
}

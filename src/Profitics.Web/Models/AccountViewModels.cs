using System.ComponentModel.DataAnnotations;

namespace Profitics.Web.Models;

public sealed class LoginViewModel
{
    [Required(ErrorMessage = "Podaj adres e-mail.")]
    [EmailAddress(ErrorMessage = "Podaj prawidłowy adres e-mail.")]
    [Display(Name = "Adres e-mail")]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = "Podaj hasło.")]
    [DataType(DataType.Password)]
    [Display(Name = "Hasło")]
    public string Password { get; set; } = string.Empty;

    [Display(Name = "Zapamiętaj sesję")]
    public bool RememberMe { get; set; }

    public string? ReturnUrl { get; set; }
}

public sealed class ChangePasswordViewModel
{
    [Required(ErrorMessage = "Podaj obecne hasło.")]
    [DataType(DataType.Password)]
    [Display(Name = "Obecne hasło")]
    public string CurrentPassword { get; set; } = string.Empty;

    [Required(ErrorMessage = "Podaj nowe hasło.")]
    [MinLength(8, ErrorMessage = "Nowe hasło musi mieć co najmniej 8 znaków.")]
    [DataType(DataType.Password)]
    [Display(Name = "Nowe hasło")]
    public string NewPassword { get; set; } = string.Empty;

    [Required(ErrorMessage = "Potwierdź nowe hasło.")]
    [Compare(nameof(NewPassword), ErrorMessage = "Nowe hasło i potwierdzenie muszą być identyczne.")]
    [DataType(DataType.Password)]
    [Display(Name = "Potwierdź nowe hasło")]
    public string ConfirmPassword { get; set; } = string.Empty;

    public bool IsForced { get; set; }
}

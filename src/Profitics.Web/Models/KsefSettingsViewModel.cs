using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;
using Profitics.Domain.Enums;

namespace Profitics.Web.Models;

public sealed class KsefSettingsViewModel
{
    [Required(ErrorMessage = "Podaj 10-cyfrowy numer NIP firmy.")]
    [Display(Name = "NIP firmy (kontekst KSeF)")]
    public string CompanyNip { get; set; } = string.Empty;

    [Display(Name = "Środowisko KSeF 2.0")]
    public KsefEnvironment Environment { get; set; } = KsefEnvironment.Test;

    [Display(Name = "Tryb uwierzytelniania")]
    public KsefAuthMode AuthMode { get; set; } = KsefAuthMode.Token;

    [Display(Name = "Nowy token autoryzacyjny KSeF (opcjonalnie przy edycji)")]
    [DataType(DataType.Password)]
    public string? PlaintextToken { get; set; }

    [Display(Name = "Plik certyfikatu (.p12 / .pfx)")]
    public IFormFile? CertificateFile { get; set; }

    [Display(Name = "Hasło certyfikatu (opcjonalnie przy edycji)")]
    [DataType(DataType.Password)]
    public string? CertificatePassword { get; set; }

    [Display(Name = "Włącz automatyczną synchronizację w tle")]
    public bool AutoSyncEnabled { get; set; }

    [Range(5, 1440, ErrorMessage = "Interwał synchronizacji musi wynosić od 5 do 1440 minut.")]
    [Display(Name = "Interwał synchronizacji (minuty)")]
    public int SyncIntervalMinutes { get; set; } = 15;

    public bool HasToken { get; set; }

    public string? MaskedToken { get; set; }

    public bool HasCertificate { get; set; }

    public KsefConnectionStatus ConnectionStatus { get; set; } = KsefConnectionStatus.NotConfigured;

    public DateTime? LastConnectionTestAtUtc { get; set; }

    public string? LastErrorMessage { get; set; }

    public DateTime? LastSyncedKsefTimestampUtc { get; set; }

    public KsefSyncPanelViewModel? SyncPanel { get; set; }
}

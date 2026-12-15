# Wdrożenie Profitics na Azure Free Tier (`austriaeast` / `rg-profitics-prod`)

Niniejsza instrukcja opisuje bezpłatne (lub minimalnokosztowe) produkcyjne uruchomienie **Profitics** w chmurze **Microsoft Azure** przy zachowaniu pełnej kompatybilności z trybem lokalnym Docker Compose.

---

## 1. Architektura Free Tier i zasoby Azure

| Zasób | Nazwa / SKU | Zachowanie oszczędnościowe |
| :--- | :--- | :--- |
| **Resource Group** | `rg-profitics-prod` (`austriaeast`) | Pojedyncza grupa zasobów dla całego stosu |
| **Azure Container Apps** | `ca-profitics-web` (`0.25 vCPU`, `0.5 GiB`) | `minReplicas: 0`, `maxReplicas: 1` (scale-to-zero; proby uderzają wyłącznie w bezbazowy `GET /health`) |
| **Azure SQL Database** | Serverless `GP_S_Gen5_1`, `useFreeLimit: true` | Free Offer (100 tys. vCore-s/mies. + 32 GB); `autoPauseDelay: 15 min`; `AutoPause` po limicie |
| **Azure Storage Account** | `Standard_LRS` (`StorageV2`) | Prywatne kontenery Blob Storage (`Storage:Provider=AzureBlob`) |
| **Data Protection** | Tabela `dbo.DataProtectionKeys` | Klucze ciasteczek sesji i tokenów KSeF przeżywają redeploye kontenera |
| **Harmonogram** | GitHub Actions (`ksef-cron.yml`) | 2× dziennie (07:00 i 19:00 UTC) synchroniczny `POST /api/cron/daily-sync` (Hangfire wyłączony) |

---

## 2. Krok 1 — Przygotowanie Resource Group i Service Principala

Jeśli jeszcze nie utworzyłeś grupy i poświadczeń:

```bash
az group create --name rg-profitics-prod --location austriaeast
```

Upewnij się, że sekret `AZURE_CREDENTIALS` zawiera JSON Service Principala z rolą `Contributor` (lub `Owner`) nad `rg-profitics-prod`.

---

## 3. Krok 2 — Wdrożenie infrastruktury (`infra/main.bicep`)

1. Wygeneruj silny klucz do crona (np. 32+ bajty Base64/Hex) i hasło administratora SQL oraz hasło startowe admina aplikacji.
2. Wypchnij pierwszy obraz na GHCR lub ustaw docelowy tag w `--parameters imageTag=ghcr.io/<twoj-owner>/profitics-web:latest`.
   > Jeśli pakiet na `ghcr.io` jest prywatny, przekaż także `ghcrUsername` i `ghcrToken` (PAT z uprawnieniem `read:packages`), albo ustaw pakiet GHCR jako publiczny.
3. Uruchom wdrożenie Bicep:

```bash
az deployment group create \
  --resource-group rg-profitics-prod \
  --template-file infra/main.bicep \
  --parameters \
    location=austriaeast \
    containerAppName=ca-profitics-web \
    imageTag=ghcr.io/<OWNER>/profitics-web:latest \
    sqlAdminLogin=profiticsadmin \
    sqlAdminPassword='<SILNE_HASLO_SQL>' \
    cronApiKey='<LOSOWY_SEKRET_CRON>' \
    defaultAdminPassword='<HASLO_ADMINA_PROFITICS>'
```

4. Zanotuj wyjściowe `containerAppUrl` (np. `https://ca-profitics-web.<...>.austriaeast.azurecontainerapps.io`).

---

## 4. Krok 3 — Weryfikacja opcji „Auto-pause when free limit is reached” w Azure SQL

Szablon [`infra/main.bicep`](../infra/main.bicep) ustawia automatycznie:
- `useFreeLimit: true`
- `freeLimitExhaustionBehavior: 'AutoPause'`
- `autoPauseDelay: 15`

Po pierwszym wdrożeniu wejdź jednorazowo w **Azure Portal -> SQL databases -> `ProfiticsDb` -> Compute + storage**:
- Potwierdź, że włączona jest oferta **Free Offer (Azure SQL Database free)**,
- Potwierdź zaznaczoną opcję **Auto-pause the database when free limit is reached** oraz **Auto-pause delay = 15 minutes** (zapobiega niespodziewanym opłatom po przekroczeniu miesięcznego darmowego limitu).

---

## 5. Krok 4 — Konfiguracja sekretów w GitHub (`Settings -> Secrets and variables -> Actions`)

Dodaj dokładnie 3 sekrety repozytorium:
- `AZURE_CREDENTIALS` — JSON Service Principala z dostępem do `rg-profitics-prod`.
- `CRON_API_KEY` — dokładnie ta sama wartość co `cronApiKey` przekazana do Bicep / Container App (`Cron__ApiKey`).
- `PROFITICS_APP_URL` — adres HTTPS z wyjścia Bicep (`https://ca-profitics-web.<...>.azurecontainerapps.io`, bez końcowego slasha).

---

## 6. Krok 5 — Weryfikacja po wdrożeniu

1. **Liveness bez bazy (ACA probe):**
   ```bash
   curl -i "$PROFITICS_APP_URL/health"
   # Oczekiwane: 200 OK ("Healthy") bez wybudzania uśpionej bazy SQL
   ```
2. **Diagnostyka gotowości SQL (wybudza bazę tylko podczas ręcznego testu):**
   ```bash
   curl -i "$PROFITICS_APP_URL/health/ready"
   # Oczekiwane: 200 OK ("Healthy") (przy cold starcie Serverless SQL pierwsze wybudzanie trwa ~15–60s; EF Core + Polly automatycznie ponawiają połączenie)
   ```
3. **Ręczne wywołanie crona:** uruchom workflow **Daily KSeF Sync & Overdue Cron** (`workflow_dispatch`) w zakładce Actions na GitHubie i sprawdź odpowiedź JSON HTTP `200 OK`.
4. **Pierwsze logowanie:** otwórz `$PROFITICS_APP_URL`, zaloguj się jako `admin@profitics.local` i zmień wymuszone hasło startowe. Następnie skonfiguruj KSeF w `/Settings/Ksef` (klucze szyfrowania zapiszą się trwale w `dbo.DataProtectionKeys`).

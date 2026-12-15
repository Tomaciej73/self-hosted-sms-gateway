# SMS Gateway

Niezależna bramka do centralnego kolejkowania, wysyłki i rozliczania wiadomości SMS. Aplikacje integrują się przez wersjonowane REST API lub adapter zgodny z częścią SMS Gateway for Android używaną przez KoleoWatch. Panel Blazor SSR pozwala zarządzać kluczami, dostawcami, limitami i historią.

Bramka jest modularnym monolitem ASP.NET Core na .NET 10 LTS. EF Core zapisuje dane i kolejkę w SQLite. BackgroundService przetwarza zlecenia oraz uzgadnia statusy. Mock działa lokalnie i symuluje przyjęcie oraz doręczenie. Adapter SMSIK ma gotowy zweryfikowany publicznie profil wysyłki. Warunki odbioru rzeczywistej integracji opisano w [konfiguracji SMSIK](docs/smsik.md).

## Szybki start na Mock

1. Skopiuj `.env.example` do `.env`. Do testu lokalnego ustaw `SMS_GATEWAY_ENVIRONMENT=Development` i zachowaj nasłuch na loopback.
2. Uruchom `docker compose up -d --build --wait gateway`, aby zbudować obraz lokalnie i wystartować bramkę. Utwórz administratora za pomocą plików sekretów. [Instrukcja uruchomienia](docs/deployment.md)
3. Otwórz `/admin/login`. W **Ustawieniach** włącz wysyłkę, pozostawiając tryb symulacji. W **Aplikacjach** dodaj klienta i wygeneruj klucz.
4. Wyślij próbkę przez panel albo REST i sprawdź status w historii wiadomości. [Przykłady cURL, Node.js, C# i Python](docs/examples.md)

## Dokumentacja

- [Instalacja lokalna i produkcyjna, reverse proxy, migracje i kopie](docs/deployment.md)
- [Panel, limity, rezerwacje i naliczanie kosztów](docs/admin.md)
- [Bramka poczty SMTP i konfiguracja KoleoWatch](docs/email.md)
- [REST i OpenAPI](docs/api.md)
- [Podłączenie istniejącego KoleoWatch](docs/koleowatch.md)
- [Bezpieczeństwo, sekrety i retencja](docs/security.md)
- [Architektura i źródła kontraktów](docs/architecture.md)
- [Stan prac](docs/progress.md) · [Raport odbioru](docs/report.md)

## Weryfikacja

```bash
dotnet test -c Release
dotnet list package --vulnerable --include-transitive
```

Testy obejmują lokalny HTTP, SQLite i mocki operatora. Instrukcje prób z Dockerem oraz Chromium są w [raporcie](docs/report.md).

## Rozwiązywanie problemów

| Objaw | Gdzie sprawdzić |
| --- | --- |
| Panel w Production zwraca 403 | Sprawdź HTTPS, X-Forwarded-Proto, X-Forwarded-For i adres zaufanego proxy. |
| API zwraca 401 | Sprawdź klucz, termin jego ważności i stan aplikacji. W adapterze Basic Auth login to prefiks, a hasło to pełny klucz. |
| API zwraca 409 | Klucz był już wykorzystany. Natywne API porównuje parametry wysyłki. Adapter KoleoWatch odpytuje wiadomość pod tym samym identyfikatorem. |
| API zwraca 429 | Sprawdź kod w Problem Details, limit ruchu, wiadomości, segmentów, odbiorcy lub kosztów. |
| Wiadomość jest w stanie Unknown | Sprawdź próbę w historii i status u operatora przed ręczną decyzją o kolejnym zleceniu. |
| `/health/ready` zwraca 503 | Wykonaj migrację i potwierdź, że użytkownik kontenera ma prawa zapisu do katalogu danych. |
| Saldo SMSIK pokazuje „Brak danych” | Włącz odczyt dopiero po uzyskaniu potwierdzonej dokumentacji odpowiedzi i dodaniu adaptera statusów finansowych. |

Licencja [MIT](LICENSE).

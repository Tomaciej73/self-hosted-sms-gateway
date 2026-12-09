# Changelog

## Unreleased

- Worker używa trwałej kolejki z dzierżawami i zachowuje stan Unknown po niejednoznacznej próbie.
- Dodano adapter wysyłki SMSIK z idempotencją i bezpiecznym domyślnym wyłączeniem wysyłki na żywo.
- Dostawcy są wymienni. Mock symuluje przyjęcie i doręczenie bez połączeń z operatorem.
- Dodano model SQLite oraz bezpieczną inicjalizację konfiguracji.
- Rozpoznano kontrakty SMSIK i SMSGate oraz zgodność z KoleoWatch.
- Dodano solution .NET 10, Blazor SSR, healthcheck, test uruchomienia i konfigurację Compose.

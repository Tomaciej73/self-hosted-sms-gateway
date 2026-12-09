# Changelog

## Unreleased

- Dodano tekstowe logi z datą, czasem i kolorem poziomu oraz diagnostykę nagłówków proxy przy odpowiedzi `https_required`.
- Walidacja startowa wskazuje konkretne klucze konfiguracji. Polecenie `--check-config` sprawdza je w zadaniu jednorazowym.
- Compose buduje obraz bramki lokalnie i pomija próbę jego pobrania z rejestru.
- Uzupełniono instrukcję wdrożenia, przykłady REST i raport odbioru. Doprecyzowano walidację polskich numerów komórkowych SMSIK.
- Rozbudowano test awarii kontenera, webhooków, przełącznika wysyłki i panelu oraz zweryfikowano rozliczenia walutowe.
- Zweryfikowano integrację rzeczywistego klienta KoleoWatch po HTTPS z bramką Mock i opisano konfigurację.
- Dodano konfigurację trwałych wolumenów, plików sekretów i kopii SQLite z odtworzeniem w trybie wstrzymanej wysyłki.
- Dodano retencję historii, ochronę danych wyszukiwania, nagłówki bezpieczeństwa i konfigurację zaufanych proxy.
- Dodano budżety, limity globalne i per aplikacja, reguły odbiorców oraz weryfikację segmentów GSM-7 i UTF-16.
- Dodano panel Blazor SSR i obsługę administratora opartą na ASP.NET Core Identity.
- Dodano uzgadnianie statusów, ochronę webhooków i synchronizację symulowanych doręczeń.
- Udostępniono JSON API z izolacją klientów i podzbiorem SMSGate dla KoleoWatch.
- Worker używa trwałej kolejki z dzierżawami i zachowuje stan Unknown po niejednoznacznej próbie.
- Dodano adapter wysyłki SMSIK z idempotencją i bezpiecznym domyślnym wyłączeniem wysyłki na żywo.
- Dostawcy są wymienni. Mock symuluje przyjęcie i doręczenie bez połączeń z operatorem.
- Dodano model SQLite oraz bezpieczną inicjalizację konfiguracji.
- Rozpoznano kontrakty SMSIK i SMSGate oraz zgodność z KoleoWatch.
- Dodano solution .NET 10, Blazor SSR, healthcheck, test uruchomienia i konfigurację Compose.

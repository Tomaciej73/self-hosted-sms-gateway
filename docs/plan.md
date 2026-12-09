# Plan wdrożenia i kryteria odbioru

| Etap | Zakres | Weryfikacja |
|---|---|---|
| 0 | Audyt źródeł, aktualizacja obu checkoutów, architektura | Potwierdzony publiczny profil SMSIK, zapisane luki w kontrakcie i zgodność z KoleoWatch. |
| 1 | Solution, konfiguracja, metadane projektu, kontenery | Kompilacja .NET i pierwszy test startu. |
| 2 | Encje i migracje SQLite | Test migracji i unikalności. |
| 3 | Kontrakt, rejestr i resolver dostawców, mock | Test wyboru, capability i wysyłki bez sieci. |
| 4 | Transport SMSIK | Testy HTTP na syntetycznych odpowiedziach oraz konserwatywne postępowanie z niejednoznacznym wynikiem. |
| 5 | Trwała kolejka oraz dzierżawy | Test atomowego przejęcia, TTL, utraty workera i ponowienia. |
| 6 | REST, OpenAPI i adapter Android | Weryfikacja idempotencji, izolacji, Basic Auth, statusu i konfliktu. |
| 7 | Aktualizacje stanu, podpis i polling | Testy monotoniczności, deduplikacji i podpisu. Włączenie kanałów SMSIK po potwierdzeniu kontraktu. |
| 8 | Panel Blazor SSR | Ręczny i automatyczny test najważniejszych formularzy i kontroli dostępu. |
| 9 | Kodowanie, rezerwacje i limity | Testy GSM-7/Unicode, kosztu i równoległych operacji przy limicie. |
| 10 | Utwardzanie i retencja | Testy kluczy, CSRF, SSRF, retencji i logów. |
| 11 | Docker, migracje, backup i restore | Compose, obraz amd64/arm64, uruchomienie lokalne i próba odtworzenia. |
| 13 | Zgodność KoleoWatch | Test rzeczywistego klienta z bramką i dostawcą testowym. |
| 14–15 | Testy akceptacyjne, README i raport | Powtarzalne testy, udokumentowane ustalenia i gotowość do testu administratora. |

Kod testujemy bez rzeczywistych SMS-ów. Produkcyjny odbiór obejmuje również potwierdzenie rozliczeń i doręczenia na koncie SMSIK oraz kontrolowaną wysyłkę zatwierdzoną przez administratora.

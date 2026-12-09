# Stan prac

Ostatnia aktualizacja: 9 grudnia 2026 r.

- [x] Etap 0. Oba checkouty na main były czyste. git pull --ff-only zakończył się pomyślnie. Zweryfikowano aktualne źródła i klienta KoleoWatch. Decyzje są w [architekturze](architecture.md).
- [x] Etap 1. Solution, projekty modularne, Blazor SSR, healthcheck, MIT, Dockerfile i Compose. dotnet test: 5 testów pozytywnych. WSL ma Docker, Compose i Buildx.
- [x] Etap 2. Modele, indeksy, klucze obce, migracja EF Core i inicjalizacja SQLite. Test migracji i idempotencji per aplikacja, 7/7 testów.
- [x] Etap 3. Dodano interfejs ISmsProvider, capability, rejestr, wybór i deterministycznego dostawcę Mock. Testy 9/9.
- [ ] Etap 4, odbiór produkcyjny. Wysyłka SMSIK korzysta z publicznego OpenAPI i kontrolowanego transportu HTTPS. HTTP 429 uwzględnia Retry-After. Zweryfikowano lokalnie konfigurację, ograniczenia numerów i zachowanie przy braku potwierdzenia. Funkcje bez schematu pozostają wyłączone.
- [x] Etap 5. Trwała kolejka, atomowa dzierżawa, próby, TTL, bezpieczne ponawianie i odzyskiwanie. Testy SQLite 24/24 obejmują nowy kontekst workera i nieznany wynik po utracie dzierżawy.
- [x] Etap 6. REST, OpenAPI, klucze haszowane, izolacja, idempotencja w równoległych żądaniach i zgodność SMSGate. Testy 28/28, w tym 202/409/GET, unieważnienie klucza i Basic Auth przez HTTPS.
- [ ] Etap 7, statusy SMSIK. Deduplikacja, monotoniczne statusy, HMAC, rotacja sekretu i trwały polling są zweryfikowane z adapterami testowymi. Odbiór webhooków, saldo i polling SMSIK wymagają dokumentacji odpowiedzi z panelu.
- [x] Etap 8. Panel Blazor SSR, logowanie Identity z CSRF, klucze wyświetlane przy generowaniu, zarządzanie aplikacjami i dostawcami, historia, CSV oraz audyt. Testy 32/32 obejmują cały przepływ HTTP panelu.
- [x] Etap 9. Atomowe rezerwacje wiadomości, segmentów i kosztów oraz limity prefiksów i odbiorców. Ponowna kontrola przed wysyłką. Testy 48/48, w tym równoległe rezerwacje, rezygnacja i niejednoznaczny wynik.
- [x] Etap 10. Uwierzytelnienie i CSRF, limity przed autoryzacją, zaufane proxy, ochronne nagłówki, klucz HMAC oraz retencja automatyczna i ręczna. Testy 51/51, w tym retencja z zachowaniem idempotencji i symulacja reverse proxy.
- [x] Etap 11. Obrazy linux/amd64 i linux/arm64 zbudowane i potwierdzone metadanymi. Compose w WSL/AMD64 przeszedł migrację, bootstrap non-root, gotowość, odtworzenie kontenera, backup i restore. Testy .NET 52/52 także sprawdzają WAL i bezpieczeństwo odtworzenia. Uruchomienie na sprzęcie ARM64 pozostaje do weryfikacji.
- [x] Etap 13. Ponowny bezpieczny pull KoleoWatch na main. Rzeczywisty klient TypeScript z ea9d1b0 przeszedł test HTTPS na Mock. Sekwencja 202, 409, GET 200 i jedno doręczenie. Zachowano istniejące zmienne KoleoWatch. Środowisko testowe zostało usunięte.
- [x] Etap 14. Release 57/57, sprawdzenie zależności NuGet oraz pełne próby Compose na AMD64. Przerwanie kontenera w trakcie wysyłki Mock skończyło się jednym doręczeniem i dwiema próbami. Chromium potwierdził panel w dwóch szerokościach, motywy oraz wylogowanie. Ponownie zbudowano oba obrazy.
- [x] Etap 15. README, instrukcja konfiguracji, przykłady integracji i [raport](report.md) zapisane. Końcowy Release 60/60. Odnotowano przerwaną próbę ARM64 pod emulacją i warunki uruchomienia produkcyjnego.
- [ ] Odbiór SMSIK. Administrator dostarcza schematy odpowiedzi statusu, salda i użycia oraz dokumentację webhooków i okna idempotencji. Kontrolowana rzeczywista wysyłka wymaga jego zgody.

Środowisko produkcyjne pozostaje poza zakresem prac lokalnych.

# Raport odbioru SMS Gateway

Stan na 9 grudnia 2026 r. Prace wykonano w lokalnym repozytorium `self-hosted-sms-gateway` na gałęzi `main`. Bramkę przetestowano na Mock oraz na syntetycznych odpowiedziach HTTP. Testy obejmują rzeczywistego klienta KoleoWatch z rewizji `ea9d1b0`. Do odbioru produkcyjnego SMSIK potrzebna jest dodatkowa dokumentacja z panelu i kontrolowana wysyłka autoryzowana przez administratora.

## Zakres wykonany

- Modularne projekty .NET 10, EF Core ze schematem SQLite, panel SSR, OpenAPI i wersjonowane REST API.
- Klucze aplikacji, izolacja historii, logowanie Identity, CSRF, limity, walidacja połączeń dostawców, retencja i dziennik audytowy.
- Kolejka z trwałymi dzierżawami, TTL, ponowieniami z jitterem i historią prób. Przyjęcie przez bramkę, przyjęcie przez dostawcę, wysyłka i doręczenie mają osobne statusy.
- Atomowe rezerwacje wiadomości, segmentów i kosztu z ponowną kontrolą przed wysyłką. Odczyt rzeczywistego kosztu aktualizuje rozliczenie. Numery i treści są objęte retencją.
- Deterministyczny Mock oraz transport SMSIK oparty na publicznym profilu wysyłki. Dwustronna zgodność adaptera z istniejącym klientem KoleoWatch bez zmian w jego repozytorium.
- Obrazy Linux AMD64 i ARM64, Compose, bootstrap administratora, migracje i odtworzenie bazy. Instrukcje dotyczą Nginx, Caddy i Traefika.

## Wyniki weryfikacji

| Próba | Wynik |
| --- | --- |
| `dotnet test -c Release` | 60 zaliczonych, 0 nieudanych, 0 pominiętych. |
| `dotnet list package --vulnerable --include-transitive` | W użytym źródle NuGet brak zgłoszonych podatnych pakietów bezpośrednich i przechodnich dla sześciu projektów. |
| REST i limity | Uwierzytelnianie, wygaśnięcie i odwołanie klucza, izolacja, idempotencja w równoległych żądaniach, budżety, polskie i zagraniczne numery oraz wyłącznik wysyłki. |
| SMSIK na imitacji HTTP | Poprawny profil wysyłki i zachowanie klucza między próbami, brak środków, HTTP 429 i Retry-After, HTTP 500, timeout, niewłaściwy numer i waluta. |
| Zdarzenia dostawcy | Weryfikacja surowego HMAC, rotacja, limit czasu, deduplikacja oraz zachowanie doręczenia przy zdarzeniach otrzymanych w innej kolejności. Testowany był adapter testowy. |
| Docker Compose na WSL AMD64 | Start z migracjami, bootstrap, UID 1654, gotowość, odtworzenie kontenera, backup i restore zakończone prawidłowo. |
| Awaria kontenera podczas Mock | Kontener zakończono w stanie Processing. Po restarcie i końcu dzierżawy odnotowano jedną wiadomość doręczoną w dwóch próbach. Ponowiony POST rozpoznał ten sam wpis. |
| Obraz Linux ARM64 | Build i metadane architektury poprawne. Próba migracji pod lokalną emulacją została przerwana po przekroczeniu czasu. Uruchomienie na docelowym ARM64 pozostaje do weryfikacji. |
| KoleoWatch po HTTPS | Rzeczywisty klient TypeScript przeszedł POST 202, ponowny POST 409 i GET 200. Powstała jedna wiadomość, doręczona przez Mock. |
| Chromium | Sześć widoków panelu, szerokość 390 i 1440 px, utrwalenie jasnego i ciemnego motywu oraz wylogowanie. |

Skrypty odtwarzające próby są w [instrukcji Docker](deployment.md#próby-w-dockerze) i [instrukcji KoleoWatch](koleowatch.md#test-z-prawdziwym-klientem-koleowatch). Kontenery i wolumeny testowe zostały usunięte. Pliki pobranej emulacji zachowano w ignorowanym `.local/arm-qa-tools`.

## Ustalenia i ograniczenia

- Publiczna specyfikacja SMSIK potwierdza profil żądania wysyłki. Publiczny przykład pokazuje odpowiedź z `queued` i cenę w groszach. Schematy odpowiedzi statusu, salda i użycia oraz struktura zdarzeń webhook są potrzebne z panelu dewelopera. Mechanizmy bramki działają na adapterze testowym. [OpenAPI SMSIK](https://www.smsik.pl/api/v1/openapi.json) · [Przykład SMS API](https://www.smsik.pl/sms-api) · [Panel dewelopera SMSIK](https://www.smsik.pl/dashboard/developer/docs)
- Przy niejednoznacznym wyniku rzeczywistej wysyłki kolejka przechodzi w `Unknown`. Rekord zachowuje rezerwację w danym okresie. Brak potwierdzonego okna idempotencji SMSIK ogranicza bezpieczne ponawianie. Po odtworzeniu kopii bramka wyłącza wysyłkę i zachowuje stan nieznany dla rzeczywistych zleceń, które mogły już zostać przekazane dostawcy.
- Konto bramki ma jedną walutę rozliczeń. Taryfa w bazie to konfigurowalna kwota w najmniejszej jednostce. SMSIK zwraca ceny w PLN. Zastosowano rezerwację według oszacowania i rozliczenie oparte na faktycznej cenie z potwierdzenia, gdy ją zwrócono.
- Testy wykryły konflikt tras formularza logowania, zapytanie panelu nieprzekładalne na SQLite i brak wyraźnej kontroli waluty profilu SMSIK. Kod formularza, zapytania i rozliczeń poprawiono przed końcową weryfikacją.
- Protokół Basic Auth oraz zakres danych adaptera są dopasowane do istniejącego kodu KoleoWatch. Outbox KoleoWatch pokazuje stan `Przekazano`, a właściwy stan doręczenia udostępnia bramka. [Repozytorium KoleoWatch](https://github.com/Tomaciej73/koleo_scrapper)

## Konfiguracja wdrożenia

| Obszar | Wymagana konfiguracja |
| --- | --- |
| Compose | Opcjonalny lokalny tag `SMS_GATEWAY_IMAGE`, adres i port publikacji, trwałe katalogi danych i kluczy, ścieżka katalogu sekretów. |
| HTTPS | Certyfikat i domena reverse proxy oraz `SMS_GATEWAY_TRUSTED_PROXY` zgodny z adresem proxy widzianym przez kontener. |
| Bootstrap | `Gateway__Bootstrap__UserName` oraz `Gateway__Bootstrap__Password` przekazane jednorazowo do zadania bootstrapu. |
| Klienci | Osobny klucz z panelu dla każdej aplikacji. KoleoWatch używa prefiksu i pełnego klucza przez HTTPS. |
| SMSIK | `Gateway__Credentials__smsik__ApiKey` albo klucz pod własną referencją, zatwierdzony URL, taryfa i budżet. Flagi `SMS_GATEWAY_SMSIK_CONTRACT_APPROVED` i `SMS_GATEWAY_ALLOW_LIVE_PROVIDERS` pozostają wyłączone do odbioru. |
| Test na żywo | Odblokowanie `Gateway:AllowLiveTest` i zatwierdzony E.164 w `Gateway:AdminTestRecipient` po uzyskaniu zgody. |

Uruchom Compose za HTTPS, wykonaj migrację i bootstrap idące w osobnych zadaniach. W panelu włącz wysyłkę w trybie symulacji i przygotuj aplikację. Przed przejściem na SMSIK przejdź przez odbiór kontraktu i test administratora. [Instrukcja produkcyjna i procedura odtworzenia](deployment.md) · [Warunki odbioru SMSIK](smsik.md)

## Commity

| Etap | Commit | Zakres |
| --- | --- | --- |
| 0 | `7129bb4` | Audyt źródeł i plan |
| 1 | `6a02953` | Solution i podstawowa konfiguracja |
| 2 | `4bf0a8c` | Model i migracja SQLite |
| 3 | `091601a` | Kontrakty dostawców i Mock |
| 4 | `3230c5c` | Zweryfikowany publicznie profil wysyłki SMSIK |
| 5 | `f3bd80c` | Trwała kolejka i dzierżawy |
| 6 | `c670f89` | API i adapter zgodności |
| 7 | `a3dbc62` | Pilnowanie kolejności statusów i podstawy webhooków |
| 8 | `fd95eb6` | Blazor SSR i administracja |
| 9 | `6ac4a3e` | Limity i koszty |
| 10 | `d775201` | Bezpieczeństwo i retencja |
| 11 | `a77175f` | Docker i sprawdzony backup/restore |
| 13 | `9d9770a` | Integracja klienta KoleoWatch |
| 14 | `debb593` | Testy awarii, panelu i kontroli wysyłki |
| 15 | Commit zawierający raport | README, instrukcje, raport i potwierdzony zakres numerów SMSIK |

Polecenie `git log --oneline 2eeabef..HEAD` wyświetla wszystkie commity z tego wdrożenia lokalnego.

# Integracja z KoleoWatch

KoleoWatch korzysta z istniejącego klienta SMS Gateway for Android i zachowuje swój mechanizm powiadomień. Gateway działa jako niezależna usługa z własnymi kluczami i może obsługiwać dowolnego klienta REST. Zgodność potwierdzono z kodem KoleoWatch `ea9d1b0`. [Repozytorium KoleoWatch](https://github.com/Tomaciej73/koleo_scrapper) · [Kontrakt SMSGate](https://docs.sms-gate.app/features/sending-messages/)

## Podłączenie

1. Uruchom bramkę za HTTPS. W panelu dodaj aplikację KoleoWatch, ustaw jej limity i wygeneruj klucz.
2. W środowisku testowym bramki włącz wysyłkę w trybie symulacji. W konfiguracji testowego KoleoWatch ustaw poniższe wartości. Adres wpisz z pełną ścieżką, bez znaku ukośnika po `messages`.
3. Odtwórz kontener tej instancji KoleoWatch. Wyślij próbne powiadomienie i porównaj historię bramki ze stanem wysyłki KoleoWatch. Dotychczasowy wybór SMSAPI wraca po zmianie `SMS_PROVIDER` na `smsapi` i użyciu konfiguracji tego dostawcy.

```dotenv
SMS_ENABLED=true
SMS_PROVIDER=android
SMS_GATEWAY_MESSAGES_URL=https://<host-bramki>/3rdparty/v1/messages
SMS_GATEWAY_USERNAME=<prefiks-klucza-aplikacji>
SMS_GATEWAY_PASSWORD=<pełny-klucz-aplikacji>
SMS_REQUEST_TIMEOUT_MS=10000
SMS_MESSAGE_TTL_SECONDS=300
```

Ustaw TTL odpowiednio do ważności powiadomień i limitu bramki. Login i hasło Basic Auth to dane aplikacji bramki, oddzielone od klucza SMSIK. Sekrety pozostają w lokalnej konfiguracji. Plik konfiguracyjny produkcji jest osobnym krokiem po odbiorze.

KoleoWatch przesyła `deliveryId` jako identyfikator klienta. Pierwsze przyjęcie przez bramkę zwraca **202**. Ponowienie zwraca **409**, po czym dotychczasowy klient odpytuje stan wiadomości. W historii KoleoWatch status outbox `sent` jest wyświetlany jako **Przekazano**. Stan doręczenia SMS można sprawdzić w panelu i API bramki. E-mail oraz ścieżka SMSAPI działają nadal według dotychczasowej konfiguracji.

## Test z prawdziwym klientem KoleoWatch

Z katalogu bramki uruchom skrypt w PowerShell 7 z .NET 10 i Node.js 24. Podaj ścieżkę checkoutu KoleoWatch z aktualnym kodem.

```powershell
./tests/koleowatch/run.ps1 -KoleoWatchRoot $KoleoWatchRoot
```

Skrypt tworzy tymczasową bazę, konto i certyfikat lokalnego HTTPS. Ładuje rzeczywisty plik `web/app/services/sms_gateway_service.ts` z checkoutu i wykonuje dwa zgłoszenia z tym samym identyfikatorem. Sprawdza sekwencję 202, 409 i GET 200, jeden wpis w bazie oraz doręczenie przez Mock. Uruchamia tylko lokalny proces i usuwa jego pliki tymczasowe. [Node.js 24, ładowanie modułów](https://nodejs.org/docs/latest-v24.x/api/module.html#moduleregisterhooksoptions)

Dodaj `-BrowserCheck`, aby uruchomić test panelu w Chromium z Playwright zainstalowanym w checkoutcie KoleoWatch. Test przechodzi przez sześć widoków, sprawdza szerokości 390 i 1440 px, utrwalenie jasnego i ciemnego motywu oraz wylogowanie.

# Bramka e-mail (SMTP)

W panelu **Poczta SMTP** dodajesz dostawcę wychodzącego i aplikację. Aplikacja przekazuje pocztę do Twojej bramki przez SMTP z STARTTLS. Bramka kolejkuje wiadomości w SQLite i wysyła je przez wybranego dostawcę. Możesz skonfigurować usługę zewnętrzną, np. Brevo, lub własny serwer SMTP, np. Postfix albo Stalwart.

## Włączenie SMTP na VM

Najpierw wykonaj zwykłą aktualizację. Zakładka w panelu jest dostępna po migracji bazy. Nasłuch SMTP pozostaje domyślnie wyłączony.

Przygotuj ważny certyfikat PKCS#12 (plik PFX/P12) z kluczem prywatnym dla nazwy, której aplikacje użyją w `SMTP_HOST`. Jeśli używasz Certbota, możesz wyeksportować swój certyfikat, klucz i łańcuch do tego formatu. Plik przechowuj poza checkoutem z prawem odczytu dla użytkownika procesu kontenera. Zabezpiecz także hasło do pliku. Po odnowieniu certyfikatu zaktualizuj plik i odtwórz kontener.

Ustaw zmienne `FULLCHAIN`, `PRIVATE_KEY` i `SMTP_GATEWAY_CERT_HOST_FILE` na ścieżki do plików na swoim hoście. OpenSSL zapyta o hasło do eksportowanego pliku.

```bash
umask 077
openssl pkcs12 -export -in "$FULLCHAIN" -inkey "$PRIVATE_KEY" -out "$SMTP_GATEWAY_CERT_HOST_FILE"
```

W lokalnym `.env` ustaw wartości z sekcji SMTP z `.env.example`.

| Zmienna | Co podać |
| --- | --- |
| `COMPOSE_FILE` | `compose.yaml:compose.smtp.yaml` na Linuksie. Jeśli korzystasz też z nakładki sekretów, zachowaj ją na liście. |
| `SMTP_GATEWAY_HOSTNAME` | Nazwa DNS zgodna z certyfikatem SMTP. |
| `SMTP_GATEWAY_CERT_HOST_FILE` | Ścieżka do pliku PFX/P12 na VM. |
| `SMTP_GATEWAY_CERT_PATH` | Wybrana bezwzględna ścieżka tego pliku w kontenerze. Compose zamontuje go tylko do odczytu. |
| `SMTP_GATEWAY_CERT_PASSWORD` | Hasło PFX/P12, jeżeli plik jest nim chroniony. |
| `SMTP_GATEWAY_BIND` | Domyślnie `127.0.0.1`. Jeśli aplikacja działa poza hostem, wybierz adres interfejsu dostępnego dla niej i ogranicz dostęp w firewallu. |
| `SMTP_GATEWAY_HOST_PORT` | Port widoczny dla klientów poza siecią Docker. Domyślnie `587`. |
| `SMTP_GATEWAY_DAILY_RECIPIENT_LIMIT` | Wspólny limit odbiorców na dobę UTC. Domyślnie 300. Dopasuj go do limitu dostawcy. |

Jeżeli KoleoWatch działa w innej sieci Docker lub na innej VM, sprawdź, czy z jej wnętrza można połączyć się z adresem i portem z `SMTP_HOST` i `SMTP_PORT`. Wspólna sieć Docker może używać portu kontenera z `SMTP_GATEWAY_PORT`. Nazwa używana przez aplikację nadal musi pasować do certyfikatu. SMTP to osobny port TCP. Konfiguracja HTTPS dla panelu w Nginx może pozostać taka sama.

Przy włączonych automatycznych migracjach aktualizujesz usługę standardowym poleceniem.

```bash
git pull --ff-only && docker compose up -d --build --force-recreate --remove-orphans
```

Jeśli wyłączyłeś automatyczne migracje, zastosuj `--migrate-only` zgodnie z [procedurą wdrożenia](deployment.md#aktualizacja).

## Podłączenie aplikacji

1. W **Poczta SMTP → Dodaj dostawcę SMTP** podaj host, port i tryb TLS dostawcy. Wpisz jego login i hasło lub klucz SMTP. Dla własnego serwera wymagany jest prawidłowy certyfikat zaufany przez system kontenera. Przy prywatnym CA udostępnij kontenerowi także listy unieważnień certyfikatów. **Sprawdź połączenie** wykonuje próbę połączenia i uwierzytelnienia bez wysyłania maila.
2. W **Dodaj aplikację e-mail** ustaw login, np. `koleowatch`, dozwolony pełny adres nadawcy, dostawcę i limit odbiorców. Zweryfikuj domenę nadawcy u wybranego dostawcy, jeżeli tego wymaga.
3. Wygeneruj klucz SMTP i zapisz go. Kolejne wygenerowanie klucza zastępuje poprzedni. Przycisk **Unieważnij klucz SMTP** blokuje nowe zgłoszenia z tym kluczem, również w już otwartym połączeniu.
4. Wybierz **Wyślij testowy e-mail** z adresem własnej skrzynki. Stan **Przyjęte przez SMTP** oznacza, że dostawca zaakceptował wiadomość. Dostarczenie sprawdzisz u dostawcy lub w skrzynce odbiorczej.

Do lokalnej konfiguracji KoleoWatch wpisz poniższe wartości. Zastąp znaczniki w nawiasach własnymi danymi.

```dotenv
MAIL_ENABLED=true
MAIL_MAILER=smtp
MAIL_FROM_ADDRESS=<nadawca-przypisany-aplikacji>
SMTP_HOST=<nazwa-hosta-bramki-z-certyfikatu>
SMTP_PORT=<port-widoczny-dla-KoleoWatch>
SMTP_USERNAME=koleowatch
SMTP_PASSWORD=<klucz-wygenerowany-w-panelu>
SMTP_SECURE=false
SMTP_REQUIRE_TLS=true
SMTP_REJECT_UNAUTHORIZED=true
```

Po zmianie dostawcy SMTP edytujesz jego wpis lub przypisanie w panelu. Nowe zlecenia użyją dostawcy przypisanego aplikacji w chwili przyjęcia. Zlecenia już zapisane zachowują przypisanie. Każdy odbiorca wiadomości liczy się do limitu. Bramka ponawia wysyłkę po potwierdzonych błędach przejściowych, a niepewny wynik po rozpoczęciu wysyłki trafia do historii bez automatycznego ponowienia.

Hasła dostawców i treść kolejki są chronione kluczami Data Protection. Klucz aplikacji jest zapisywany jako skrót. Po zakończeniu przetwarzania bramka usuwa treść i listę odbiorców z kolejki. Przywracanie kopii oznacza oczekujące wiadomości jako niepewne, żeby uniknąć ponownej wysyłki. Zabezpiecz kopie wolumenu danych i kluczy.

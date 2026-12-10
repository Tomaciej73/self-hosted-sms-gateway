# Uruchomienie i utrzymanie

## Docker Compose

Skopiuj `.env.example` do lokalnego `.env`. Ustaw adres nasłuchu, port hosta, nazwę projektu Compose i katalog plików sekretów. Program odczytuje także konfigurację .NET przez zmienne `Gateway__...`. Ustawienia wysyłki i limity z `Gateway:Defaults` oraz `Gateway:GlobalPolicy` inicjalizują pustą bazę. Późniejsze zmiany tych ustawień wprowadza się w panelu. Obraz działa jako użytkownik bez roota i przechowuje bazę, klucze i kopie w trzech wolumenach.

Do lokalnej symulacji na loopback ustaw `SMS_GATEWAY_ENVIRONMENT=Development` i zostaw wyłączone `SMS_GATEWAY_ALLOW_LIVE_PROVIDERS` oraz `SMS_GATEWAY_SMSIK_CONTRACT_APPROVED`. W produkcji ustaw `Production` i umieść bramkę za HTTPS.

Compose buduje bramkę na hoście z bieżącego checkoutu. `SMS_GATEWAY_IMAGE` ustawia lokalny tag gotowego obrazu, a `pull_policy: never` wyłącza jego pobieranie z rejestru. Podczas kompilacji Docker może pobrać publiczne obrazy bazowe .NET wskazane w `SMS_GATEWAY_SDK_IMAGE` i `SMS_GATEWAY_RUNTIME_IMAGE`. Lokalny build i start nie wymagają konta Docker Hub. [Dokumentacja budowania obrazów w Compose](https://docs.docker.com/reference/compose-file/build/#using-build-and-image)

```bash
docker compose build gateway
docker compose run --rm --no-deps gateway --migrate-only
docker compose up -d --no-build --wait gateway
docker compose ps
```

W produkcji ustaw `SMS_GATEWAY_AUTO_MIGRATE=false` po wykonaniu migracji w zadaniu jednorazowym. `/health/live` odpowiada, gdy działa proces HTTP. `/health/ready` sprawdza bazę. Publiczne proxy może ograniczyć oba adresy do monitoringu.

## Sekrety i pierwsze logowanie

Ustaw `SMS_GATEWAY_SECRETS_HOST_DIR` na własny katalog poza katalogiem roboczym i użyj nakładki `compose.secrets.example.yaml`. Pliki mają być czytelne dla użytkownika procesu kontenera. Sprawdź jego UID poleceniem `docker compose run --rm --no-deps --entrypoint id gateway -u` i zabezpiecz katalog uprawnieniami systemu plików. Nazwa pliku odpowiada kluczowi .NET, gdzie `__` rozdziela segmenty.

| Nazwa pliku | Zawartość |
| --- | --- |
| `Gateway__Bootstrap__UserName` | Nazwa pierwszego administratora. |
| `Gateway__Bootstrap__Password` | Jego unikalne, długie hasło. |
| `Gateway__Credentials__smsik__ApiKey` | Klucz SMSIK w konfiguracji serwerowej. Nową integrację możesz skonfigurować bezpośrednio w [panelu bramki](smsik.md#konfiguracja-w-panelu). |

```bash
docker compose -f compose.yaml -f compose.secrets.example.yaml run --rm --no-deps gateway --bootstrap-admin
docker compose -f compose.yaml -f compose.secrets.example.yaml up -d --no-build --wait gateway
```

Po poprawnym bootstrapie usuń dwa pliki bootstrapu z katalogu sekretów. Otwórz `/admin/login` i przejdź przez [konfigurację Mock](admin.md). Alternatywnie użyj mechanizmu plików sekretów wybranego orchestratora i wskaż ich katalog w `Gateway:SecretsDirectory`.

## Reverse proxy i TLS

Zakończ TLS na Nginx, Caddy lub Traefiku. Backend może przyjmować HTTP na prywatnej sieci albo loopback. W `SMS_GATEWAY_TRUSTED_PROXY` zapisz adres źródłowy proxy widziany przez bramkę. Dla Nginx działającego na hoście oraz mostka Docker często jest to adres bramy mostka. Odczytaj go dla swojego kontenera i zweryfikuj, że odpowiada połączeniu proxy. Użyj `Gateway__TrustedProxies__1` i kolejnych wpisów tylko przy wielu adapterach proxy. [Microsoft Learn o przekazywanych nagłówkach](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0)

`SMS_GATEWAY_TRUSTED_PROXY` przyjmuje jeden adres IPv4 albo IPv6, bez schematu, portu i maski sieciowej. Ustawienie z Compose jest dostępne w aplikacji jako `Gateway:TrustedProxies:0`. Sprawdź wyrenderowaną wartość poleceniem `docker compose config | grep 'Gateway__TrustedProxies__0:'`.

```bash
docker inspect --format '{{range .NetworkSettings.Networks}}{{.Gateway}}{{"\n"}}{{end}}' "$(docker compose ps -q gateway)"
```

- **Nginx**. Ustaw `proxy_pass` na prywatny adres i port z Compose. W odpowiedniej lokalizacji przekaż `Host $host`, `X-Forwarded-For $remote_addr` oraz `X-Forwarded-Proto $scheme` przez `proxy_set_header`. Ustaw limit rozmiaru żądań odpowiedni dla `Gateway:MaxRequestBytes`. Wystaw publicznie potrzebne ścieżki API oraz webhook, a `/admin` możesz ograniczyć do adresów administratorów lub sieci prywatnej. [Dokumentacja proxy Nginx](https://nginx.org/en/docs/http/ngx_http_proxy_module.html#proxy_set_header)
- **Caddy**. Użyj `reverse_proxy` do adresu backendu. Domyślne nagłówki przekazują protokół i adres klienta. Dla panelu możesz dodać osobny matcher. [Dokumentacja reverse_proxy Caddy](https://caddyserver.com/docs/caddyfile/directives/reverse_proxy)
- **Traefik**. Skieruj router HTTPS do prywatnej usługi i ustaw port usługi na `SMS_GATEWAY_PORT`. W razie ograniczeń dostępu utwórz osobny router dla `/admin`. [Dokumentacja usług HTTP Traefik](https://doc.traefik.io/traefik/reference/routing-configuration/http/load-balancing/service/)

## Logi i odpowiedź HTTPS 403

`docker compose logs -f gateway` pokazuje jednoliniowe logi z czasem ustawionym w `SMS_GATEWAY_TIME_ZONE`. Poziom logów ustawisz przez `SMS_GATEWAY_LOG_LEVEL`. Do przetwarzania maszynowego wybierz `SMS_GATEWAY_LOG_FORMAT=json`. W terminalu bez obsługi kolorów ustaw `SMS_GATEWAY_LOG_COLOR=Disabled`. [Formatowanie logów konsolowych .NET](https://learn.microsoft.com/en-us/dotnet/core/extensions/logging/console-log-formatter)

Jeśli przeglądarka używa HTTPS, a panel odpowiada `https_required`, sprawdź oba nagłówki przekazywane w bloku proxy. Tymczasowo ustaw `SMS_GATEWAY_LOG_PROXY_LEVEL=Debug`, odtwórz kontener przez `docker compose up -d gateway` i ponów wejście do panelu. Wpis `Unknown proxy` podaje źródłowy adres połączenia widziany przez bramkę. Gdy należy do Twojego proxy, wpisz ten adres bez portu jako `SMS_GATEWAY_TRUSTED_PROXY`, przywróć poziom `Warning` i odtwórz kontener. [Diagnostyka nagłówków przekazywanych przez proxy](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0#troubleshoot)

## Sprawdzenie konfiguracji przy błędzie startu

Jeśli kontener zatrzymuje się podczas walidacji konfiguracji, jego log podaje klucz ustawienia do poprawienia. Możesz wykonać tę samą walidację po zbudowaniu obrazu w zadaniu jednorazowym, bez uruchamiania serwera lub migracji.

```bash
docker compose build gateway
docker compose run --rm --no-deps gateway --check-config
```

Wynik dotyczy wartości odczytanych przez aplikację. Dostęp do bazy sprawdzisz przez `/health/ready` po starcie.

## Kopie i odtworzenie

Kopia SQLite używa mechanizmu online backup i obejmuje commity znajdujące się w WAL. Nadaj plikom kopii swoją retencję i ogranicz dostęp do nich. Kopia zawiera historię SMS. Kopia kluczy zawiera materiał umożliwiający odczyt danych chronionych przez aplikację. Przechowuj je poza hostem w chronionych lokalizacjach. [Microsoft Learn o kopiach SQLite](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/backup)

Zdefiniuj `SNAPSHOT` jako nową nazwę pliku oraz `KEY_ARCHIVE` jako prywatną ścieżkę pliku na hoście. Poniżej `docker compose` oznacza ten sam zestaw plików Compose używany przy uruchomieniu.

```bash
umask 077
docker compose run --rm --no-deps gateway --backup "$SNAPSHOT"
docker compose cp "gateway:${SMS_GATEWAY_BACKUPS_DIR:?}/$SNAPSHOT" .
docker compose exec -T gateway sh -c 'tar -C "$Gateway__KeyDirectory" -cf - .' > "$KEY_ARCHIVE"
```

Odtworzenie na tym samym hoście wykonaj podczas zatrzymanej usługi. Zmień `SMS_GATEWAY_DATABASE_FILE` na nową nazwę pliku. Procedura zostawia dotychczasową bazę na wolumenie. Na nowym hoście przekaż plik kopii do wolumenu kopii i przenieś key ring do pustego wolumenu kluczy. Zabezpiecz pliki sekretów osobno.

```bash
docker compose stop gateway
docker compose run --rm --no-deps gateway --restore "$SNAPSHOT"
docker compose run --rm --no-deps gateway --migrate-only
docker compose up -d --no-build --wait gateway
```

Odtworzenie wyłącza wysyłkę. Zlecenia rzeczywiste, które w kopii nadal oczekiwały na wysyłkę, zostają oznaczone jako nieznane, ponieważ dostawca mógł przyjąć je po utworzeniu kopii. Sprawdź historię i porównaj ją z panelem dostawcy przed ponownym włączeniem wysyłki.

## Aktualizacja

Wykonaj kopię danych i kluczy. Zaktualizuj checkout do wybranej wersji kodu i zbuduj obraz lokalnie przez `docker compose build gateway`. Zatrzymaj bramkę, wykonaj `--migrate-only` zadaniem jednorazowym i uruchom Compose z kontrolą gotowości. Sprawdź logowanie, historię oraz wysyłkę na Mock w środowisku testowym. W przypadku cofania zmiany bazy użyj odpowiadającej wersji obrazu i kopii. Pozostaw poprzedni plik bazy do czasu weryfikacji.

## Próby w Dockerze

Przekaż tag zbudowanego obrazu testowego jako `QA_IMAGE`. Testy uruchamiają oddzielne projekty Compose z tymczasowymi wolumenami, które usuwają po zakończeniu.

```bash
bash tests/deployment/compose-smoke.sh "$QA_IMAGE"
python3 tests/deployment/crash-recovery.py "$QA_IMAGE"
```

Druga próba zatrzymuje testowy kontener w trakcie pracy Mock, ponownie go uruchamia i sprawdza jedno doręczenie, dwie próby oraz zachowanie idempotencji. Opóźnienie Mock konfiguruje `Gateway:MockSendDelayMilliseconds`.

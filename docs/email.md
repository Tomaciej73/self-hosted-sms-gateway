# Bramka e-mail (SMTP)

KoleoWatch łączy się z bramką przez SMTP z STARTTLS. Bramka kolejkuje wiadomości w SQLite i przekazuje je do dostawcy skonfigurowanego w panelu. Dostawcą może być usługa zewnętrzna, np. Brevo, lub własny serwer SMTP, np. Postfix albo Stalwart.

## Aktualizacja

Przy włączonych automatycznych migracjach wykonaj standardową aktualizację.

```bash
git pull --ff-only && docker compose up -d --build --force-recreate --remove-orphans
```

Jeśli wyłączyłeś automatyczne migracje, zastosuj `--migrate-only` zgodnie z [procedurą wdrożenia](deployment.md#aktualizacja).

Compose udostępnia port TCP `2587`. Sam nasłuch SMTP uruchomisz w panelu. Aplikacja musi mieć dostęp sieciowy do adresu bramki i tego portu. Panel administracyjny nadal korzysta z osobnego połączenia HTTPS.

Jeśli wcześniej korzystałeś z `compose.smtp.yaml`, przy pierwszej aktualizacji włącz pocztę i ustaw host w panelu. W kliencie ustaw port `2587` i zaufaj nowemu certyfikatowi z panelu. Dostawcy, aplikacje, klucze i historia zostają w bazie.

## Konfiguracja w panelu

1. W **Poczta SMTP → Połączenie aplikacji z bramką** wybierz host dostępny dla KoleoWatch. Możesz użyć domeny albo adresu IP VM. Zostaw domyślny limit odbiorców lub dopasuj go do dostawcy. Zaznacz **Włącz pocztę SMTP** i zapisz. Bramka wygeneruje certyfikat zaufania oraz certyfikat dla podanego hosta. **Odśwież stan** pokazuje, czy nasłuch ruszył.
2. W **Dodaj dostawcę SMTP** podaj host, port i tryb szyfrowania dostawcy. Wpisz jego login i hasło lub klucz SMTP. Dla własnego serwera z prywatnym CA wklej publiczny certyfikat tego CA. Przy tej opcji bramka sprawdza nazwę hosta, ważność certyfikatu i łańcuch zaufania względem wklejonego CA. **Sprawdź połączenie** wykonuje próbę połączenia i uwierzytelnienia bez wysyłania maila.
3. W **Dodaj aplikację e-mail** ustaw login, np. `koleowatch`, pełny adres nadawcy, dostawcę i limit odbiorców. Zweryfikuj nadawcę u dostawcy, jeśli tego wymaga. Wygeneruj klucz SMTP. Panel pokaże blok do skopiowania do konfiguracji aplikacji. Ponowne wygenerowanie zastępuje poprzedni klucz.
4. Wybierz **Wyślij testowy e-mail** i podaj adres własnej skrzynki. Stan **Przyjęte przez SMTP** oznacza, że dostawca zaakceptował wiadomość. Dostarczenie sprawdzisz u dostawcy lub w skrzynce odbiorczej.

## Konfiguracja KoleoWatch

1. Skopiuj blok z ekranu **Klucz SMTP** do pliku `.env` KoleoWatch.
2. Pobierz `smtp-gateway-ca.pem` z panelu i umieść go w miejscu, które odczyta KoleoWatch. Ustaw `SMTP_CA_FILE` na tę ścieżkę. Użyj tego samego hosta co w panelu oraz ustawień `SMTP_REQUIRE_TLS=true` i `SMTP_REJECT_UNAUTHORIZED=true` z wygenerowanego bloku.
3. Uruchom ponownie KoleoWatch, żeby wczytał konfigurację.

W Docker Compose KoleoWatch możesz wgrać plik do wspólnego wolumenu `koleo_data`. Ustaw `KOLEO_DATA_PATH` na wartość `CONTAINER_DATA_DIR` z konfiguracji Compose KoleoWatch. W katalogu KoleoWatch wykonaj poniższe polecenie i ustaw `SMTP_CA_FILE` w aplikacji na pełną ścieżkę pliku w kontenerze.

```bash
docker compose cp smtp-gateway-ca.pem "web:${KOLEO_DATA_PATH:?Podaj katalog danych w kontenerze}/smtp-gateway-ca.pem"
```

Bramka automatycznie odnawia certyfikat serwera przy użyciu zapisanego CA. Opcja **Utwórz nowy certyfikat zaufania** zmienia CA. Po jej użyciu pobierz nowy plik PEM do podłączonych aplikacji.

Po zmianie dostawcy nowe zlecenia użyją aktualnego przypisania. Zlecenia już zapisane zachowują dostawcę. Każdy odbiorca wiadomości liczy się do limitu UTC. Bramka ponawia wysyłkę po potwierdzonych błędach przejściowych. Niepewny wynik po rozpoczęciu wysyłki trafia do historii bez automatycznego ponowienia.

Hasła dostawców, prywatny klucz CA i treść kolejki są chronione kluczami Data Protection. Klucz aplikacji jest zapisywany jako skrót. Po zakończeniu przetwarzania bramka usuwa treść i listę odbiorców z kolejki. Przywracanie kopii wyłącza pocztę SMTP i oznacza oczekujące wiadomości jako niepewne, żeby uniknąć ponownej wysyłki. Zabezpiecz kopie wolumenu danych i kluczy.

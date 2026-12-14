# Panel administratora

Panel pod `/admin` działa w Blazor SSR. Serwer wyświetla wszystkie widoki i zapisuje formularze. Przełącznik motywu zapamiętuje wybór w przeglądarce.

Pierwszego administratora tworzysz poleceniem `--bootstrap-admin`. Przekaż nazwę i hasło przez `Gateway__Bootstrap__UserName` oraz `Gateway__Bootstrap__Password` albo równoważne pliki sekretów. Po utworzeniu konta usuń dane bootstrapu z konfiguracji procesu. W produkcji panel wymaga HTTPS.

1. W **Aplikacjach** utwórz i włącz klienta. Wygeneruj klucz i zapisz go na ekranie wyniku. Panel przechowuje hash, prefiks i metadane klucza. Prefiks jest nazwą użytkownika dla adaptera Basic Auth.
2. W **Dostawcach** użyj **Mock**, aby zasymulować kolejkę i doręczenie, lub [skonfiguruj SMSIK](smsik.md), aby nadać prawdziwy SMS. Ręczne testy Mock i SMSIK z kluczem z panelu działają niezależnie od trybu wysyłki z aplikacji. Używają kolejki i limitów oraz trafiają do audytu. Test przez SMSIK wymaga potwierdzenia kosztu.
3. **Przegląd** pokazuje kolejkę, statystyki, koszty, status konfiguracji dostawców i dostępne saldo. Dane symulowane są rozliczane osobno od rzeczywistych. Gdy wiadomości nie mają potwierdzonych kosztów lub dostawca nie publikuje salda, panel wyświetla „Brak danych”.
4. W **Historii SMS** można filtrować wpisy, sprawdzać szczegóły i historię prób oraz eksportować CSV. Eksport jest ograniczony przez `Gateway:MaxExportRows` i zapisywany w audycie.
5. W **Audycie** sprawdzisz zmiany konfiguracji, logowania, klucze i zdarzenia dotyczące wysyłki.

## Logowanie dwuskładnikowe (2FA)

Po aktualizacji istniejące konto zachowuje dotychczasowe logowanie. Drugi składnik włączasz w panelu. Nie wymaga nowych zmiennych w `.env`, konta SMSIK ani wysyłania SMS-ów.

1. Zaloguj się i wybierz **Ustawienia → Skonfiguruj 2FA**.
2. Wpisz bieżące hasło i kliknij **Pokaż kod QR i klucz**.
3. Dodaj nowe konto w Google Authenticator, Microsoft Authenticator lub innej aplikacji TOTP. Zeskanuj QR. Jeśli korzystasz z tego samego telefonu, rozwiń opcję ręczną, skopiuj klucz i wybierz kod zależny od czasu.
4. Wpisz sześć cyfr z aplikacji i kliknij **Włącz logowanie dwuskładnikowe**. Dopiero poprawny kod aktywuje ochronę. Pozostałe sesje administratora wygasną.
5. Zapisz kody odzyskiwania poza telefonem, np. w menedżerze haseł. Pełny zestaw jest wyświetlany tylko raz. Domyślnie otrzymasz osiem kodów.

Licznik na ekranie parowania pokazuje pozostały czas. Po wygaśnięciu ekran wraca do pola hasła. Potwierdź hasło, aby wygenerować nowy QR, i użyj nowego wpisu w aplikacji uwierzytelniającej.

Przy kolejnych logowaniach wpisz nazwę użytkownika i hasło, a następnie kod z aplikacji. Każdy kod można wykorzystać tylko raz, także kod wpisany przy aktywacji. Jeśli kod się nie zmienił, poczekaj na następny. Sprawdź synchronizację czasu na telefonie i serwerze, jeśli kolejne kody są odrzucane.

**Po utracie telefonu** wpisz kod odzyskiwania zamiast kodu z aplikacji. W **Ustawieniach → Zarządzaj 2FA** podaj hasło i inny, niewykorzystany kod, aby wyłączyć 2FA i od razu sparować nowy telefon. Po zalogowaniu ostatnim kodem bramka wyświetli nowy zestaw. Wymiana zestawu unieważnia wszystkie poprzednie kody. Jeśli utracisz telefon i wszystkie kody, samym hasłem nie odzyskasz dostępu.

## Limity i wycena

Limity globalne i limity aplikacji działają jednocześnie. Puste pole pomija wybraną regułę, a wartość zero wyczerpuje dany limit. Pozostawienie pustej listy prefiksów dopuszcza wszystkie kraje zgodne z E.164 i możliwościami dostawcy. Blokowane prefiksy mają pierwszeństwo i pozwalają wyłączyć konkretne zakresy numeracji. Przenośność numerów może zmienić typ numeru przypisany pierwotnemu zakresowi.

Bramka rezerwuje wiadomości, segmenty i koszt na dzień i miesiąc UTC planowanej wysyłki. Worker ponownie sprawdza aktualny termin, taryfę i limity przed wysłaniem. Limit odbiorcy korzysta z przesuwnego okna i uwzględnia rezerwacje wcześniej zaplanowane na późniejszą godzinę. Tryb symulacji ma oddzielne rozliczenie.

Wprowadź cenę segmentu w konfiguracji dostawcy w najmniejszej jednostce waluty, np. w groszach dla PLN. Przy aktywnym budżecie bramka wymaga znanej wyceny. Po otrzymaniu rzeczywistego kosztu używa go w rozliczeniu. Gdy dostawca zaakceptuje droższy SMS niż podana taryfa, bramka wcześniej może zarezerwować tylko oszacowaną kwotę. Ustaw stawkę pokrywającą najwyższy przewidywany koszt segmentu. Anulowanie, wygaśnięcie przed wysyłką i potwierdzone odrzucenie zwalniają rezerwację. Nieznany wynik zachowuje rezerwację do końca danego okresu rozliczeniowego.

Transliteracja działa po włączeniu w panelu i przekazaniu parametru `transliterate` w żądaniu natywnym. Szacunek segmentów liczy znaki rozszerzone GSM-7 jako dwie jednostki i uwzględnia nagłówki SMS wieloczęściowych oraz pary znaków UTF-16. [3GPP TS 23.038](https://www.etsi.org/deliver/etsi_ts/123000_123099/123038/18.00.00_60/ts_123038v180000p.pdf#page=21)

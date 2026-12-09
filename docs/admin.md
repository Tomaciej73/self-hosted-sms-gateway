# Panel administratora

Panel pod `/admin` działa w Blazor SSR. Serwer wyświetla wszystkie widoki i zapisuje formularze. Przełącznik motywu zapamiętuje wybór w przeglądarce.

Pierwszego administratora tworzysz poleceniem `--bootstrap-admin`. Przekaż nazwę i hasło przez `Gateway__Bootstrap__UserName` oraz `Gateway__Bootstrap__Password` albo równoważne pliki sekretów. Po utworzeniu konta usuń dane bootstrapu z konfiguracji procesu. W produkcji panel wymaga HTTPS.

1. W **Aplikacjach** utwórz i włącz klienta. Wygeneruj klucz i zapisz go na ekranie wyniku. Panel przechowuje hash, prefiks i metadane klucza. Prefiks jest nazwą użytkownika dla adaptera Basic Auth.
2. W **Dostawcach** wybierz Mock do pierwszych testów. W **Ustawieniach** włącz wysyłkę w trybie symulacji. Wysyłka testowa pozwala wskazać dostawcę i aplikację, używa tej samej kolejki i trafia do audytu.
3. **Przegląd** pokazuje kolejkę, statystyki, koszty, status konfiguracji dostawców i dostępne saldo. Dane symulowane są rozliczane osobno od rzeczywistych. Gdy wiadomości nie mają potwierdzonych kosztów lub dostawca nie publikuje salda, panel wyświetla „Brak danych”.
4. W **Historii SMS** można filtrować wpisy, sprawdzać szczegóły i historię prób oraz eksportować CSV. Eksport jest ograniczony przez `Gateway:MaxExportRows` i zapisywany w audycie.
5. W **Audycie** sprawdzisz zmiany konfiguracji, logowania, klucze i zdarzenia dotyczące wysyłki.

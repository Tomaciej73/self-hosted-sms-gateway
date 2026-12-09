# Architektura SMS Gateway

Modularny monolit ASP.NET Core. Klienci wysyłają żądania REST albo używają warstwy zgodności SMS Gateway for Android. Panel Blazor SSR używa osobnego uwierzytelniania ASP.NET Core Identity. KoleoWatch jest jednym z klientów i może go zastąpić dowolna aplikacja.

| Moduł | Odpowiedzialność |
|---|---|
| Domain | Wiadomości, aplikacje, klucze, statusy, limity, rezerwacje i audyt. |
| Application | Reguły przyjmowania, planowania, kosztów, zmian statusów i abstrakcja dostawców. |
| Infrastructure | SQLite i migracje EF Core, transakcje kolejki, integracje HTTP. |
| Web | REST i OpenAPI, uwierzytelnianie, panel administracyjny i zadania w tle. |

## Zapis i wysyłka

1. Uwierzytelniony klient podaje klucz idempotencji. Gateway porównuje odcisk oryginalnego żądania w obrębie aplikacji. Identyczny retry zwraca istniejący wpis, a zmieniona treść daje HTTP 409.
2. Przyjęcie wiadomości, wybór i utrwalenie dostawcy oraz rezerwacja limitów i kosztu są jedną transakcją SQLite. Limity są sprawdzane globalnie i per aplikacja, także przy przeniesieniu terminu wysyłki na kolejny okres UTC.
3. Worker rezerwuje wiadomość i zapisuje próbę z dzierżawą w transakcji. Wywołanie HTTP odbywa się po zamknięciu transakcji. Aktualizacja wyniku wymaga aktualnego tokena dzierżawy. Wygasła dzierżawa i brak jednoznacznego wyniku oznaczają potencjalne przyjęcie przez dostawcę.
4. Stan Unknown nie uruchamia wysyłki przez innego dostawcę. Ponowienie jest możliwe tylko dla dowiedzionego braku przyjęcia lub potwierdzonego okna idempotencji tej samej usługi. Rezerwacja kosztu pozostaje przy niejednoznacznym wyniku.
5. Przyjęcie lokalne, przyjęcie przez dostawcę, wysyłka i doręczenie mają osobne statusy. Aktualizacja statusu przez dostawcę nie cofa doręczenia. Wszystkie czasy są zapisywane w UTC, a kwoty w najmniejszej jednostce waluty.

## Rozstrzygnięcie rozbieżności SMSIK

| Obszar | Dowód i decyzja |
|---|---|
| Żądanie wysyłki | Publiczne OpenAPI SMSIK 1.0.0 zwróciło HTTP 200 na www.smsik.pl. Zawiera POST /api/v1/sms/send i model ApiV1SendRequest z to_number, message, expires_at oraz idempotency_key do 64 znaków. Prefiks /api/v1 występuje zarówno w polu servers, jak i w ścieżkach. Zostanie dołączony raz. |
| Przykład odpowiedzi | Strona SMS API odpowiada temu samemu profilowi i pokazuje id, status queued, to_number oraz price_grosze. OpenAPI nie opisuje schematu odpowiedzi 200. Adapter będzie walidował potwierdzony przykład i zatrzymywał nieznane wyniki bez automatycznych ponowień. |
| Starszy opis | Oddzielna publiczna strona Dokumentacja podaje api.smsik.pl/v1, to, sender i m.in. inny limit znaków. Nie mieszamy jej z profilem potwierdzonym przez publiczne OpenAPI. |
| Idempotencja | Publiczne materiały potwierdzają ponowienie z tym samym kluczem. Nie podają okresu obowiązywania i wszystkich warunków deduplikacji. Nie włączamy automatycznego retry po niejednoznacznym wyniku SMSIK. |
| Status, saldo, zużycie | OpenAPI potwierdza GET /api/v1/sms/status, /api/v1/balance i /api/v1/usage. Schematy odpowiedzi są puste. Strona starszego profilu opisuje inny sposób paginacji niż OpenAPI. Nie interpretujemy odpowiedzi bez aktualnej dokumentacji. |
| Webhooki | Strona publiczna podaje podpis X-Webhook-Signature, HMAC-SHA256 i część nazw zdarzeń. Dokumentacja struktury zdarzeń przekierowuje do logowania. Adapter SMSIK pozostaje bez aktywnego dekodera do czasu uzyskania schematów payloadu, deduplikacji i reguł czasowych. |
| Produkcja | Przegląd pełnego kontraktu, konfiguracja zatwierdzonego konta i kontrolowany test na numer administratora wymagają udziału administratora. Testy automatyczne korzystają z lokalnych odpowiedzi. |

Źródła zweryfikowane 9 grudnia 2026 r. [OpenAPI SMSIK](https://www.smsik.pl/api/v1/openapi.json) · [SMS API](https://www.smsik.pl/sms-api) · [Cennik](https://www.smsik.pl/cennik) · [Starsza dokumentacja publiczna](https://smsik.pl/dokumentacja) · [Oficjalny panel, wymaga logowania](https://www.smsik.pl/dashboard/developer/docs).

## Zgodność z KoleoWatch

KoleoWatch wywołuje HTTPS z Basic Auth oraz pojedynczym odbiorcą w phoneNumbers, textMessage.text, ttl i stabilnym deliveryId jako id. Akceptuje każde 2xx. Przy 409 pobiera GET /messages/{id} i uznaje Pending, Processed, Sent oraz Delivered za wcześniej przyjęte. Warstwa zgodności zachowa 202 przy pierwszym przyjęciu, 409 przy powtórzeniu identyfikatora oraz odpowiedź z polem state. Klient pozostanie przy obecnym ustawieniu SMS_PROVIDER dla SMS Gateway for Android. SMSAPI i kanał e-mail działają niezależnie.

Dziennik KoleoWatch ma obecnie osobne zdarzenie o przekazaniu dostawcy. Stan sent w jego outbox oznacza przyjęcie przez transport, a nie potwierdzone doręczenie. Bramka nie będzie zwracała Delivered w odpowiedzi na samo przyjęcie. [Kod KoleoWatch](https://github.com/Tomaciej73/koleo_scrapper) · [SMSGate OpenAPI](https://api.sms-gate.app/docs/doc.json) · [SMSGate wysyłka](https://docs.sms-gate.app/features/sending-messages/).

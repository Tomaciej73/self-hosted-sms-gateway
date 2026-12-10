# Interfejs SMS Gateway

Dokument OpenAPI ma ścieżkę **/openapi/v1.json**. W środowisku testowym przygotuj aplikację i klucz, włącz wysyłkę oraz tryb symulacji.

| Metoda i ścieżka | Zastosowanie |
|---|---|
| POST /api/v1/messages | Przyjęcie do kolejki z nagłówkami X-API-Key i Idempotency-Key. Pola JSON recipient i message są wymagane. Opcjonalne ttlSeconds, scheduledAt, expiresAt i transliterate. |
| GET /api/v1/messages/{id} | Szczegóły jednej własnej wiadomości. |
| GET /api/v1/messages | Własne wiadomości. Parametry page, pageSize, status, from (włącznie) i to (wyłącznie). |
| POST /api/v1/messages/{id}/cancel | Anuluje wiadomość oczekującą lub zaplanowaną do ponowienia. |
| GET /api/v1/usage | Własna rezerwacja wiadomości, segmentów i kosztu w okresach UTC. |
| GET /api/v1/balance | Pozostały budżet przypisany bezpośrednio do aplikacji. Brak przypisanego budżetu oznacza null. Saldo współdzielonego operatora jest danymi administracyjnymi. |
| GET /api/v1/health | Sprawdzenie dostępu dla klucza. |

POST zwraca **202** oraz nagłówek Location. Powtórzenie z tym samym żądaniem zwraca **200** z dotychczasową wiadomością. Zmiana żądania z zachowaniem klucza daje **409**. Przyjęcie przez bramkę poprzedza potwierdzenia wysyłki i doręczenia. Błędy REST są opakowane w Problem Details. Serwer generuje nagłówek odpowiedzi X-Correlation-ID do korelacji żądania z logiem.

## Zgodność z KoleoWatch

Ustaw adres HTTPS zakończony **/3rdparty/v1/messages**. Dla Basic Auth użyj prefiksu klucza jako loginu i pełnego klucza jako hasła. POST przyjmuje id, textMessage.text, phoneNumbers z jednym odbiorcą oraz ttl. GET /3rdparty/v1/messages/{id} zwraca stan własnej wiadomości pod identyfikatorem klienta. POST duplikatu zwraca 409 z semantyką SMSGate. Warstwa zgodności obsługuje podzbiór używany przez KoleoWatch. Stan Unknown pozostaje widoczny jako Pending w tym adapterze, ponieważ protokół SMSGate nie ma osobnego odpowiednika.

## Statusy od dostawców

Worker uzgadnia statusy i utrwala pozycję pollingu tylko dla adapterów z odpowiednią funkcją. Endpoint POST /webhooks/{providerId} weryfikuje HMAC na surowych bajtach, a opcjonalny poprzedni sekret wygasa w ustawionym czasie. Aktywacja wymaga adaptera z potwierdzonym formatem zdarzeń. Dla SMSIK bramka obsługuje podpisane zdarzenia `sms.sent`, `sms.delivered` i `sms.failed`. [Konfiguracja webhooka w panelu](smsik.md#statusy-z-webhooka).

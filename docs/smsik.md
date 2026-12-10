# Dostawca SMSIK

Profil wysyłki opiera się na publicznym OpenAPI SMSIK 1.0.0 oraz przykładzie odpowiedzi dostawcy. Domyślna konfiguracja zawiera bazowy URL z prefiksem `/api/v1`. Adapter używa X-API-Key, pola `to_number`, terminu ważności i stabilnego identyfikatora SHA-256 o długości 64 znaków. Gdy odpowiedź zawiera `price_grosze`, koszt zapisuje w PLN w groszach. [OpenAPI SMSIK](https://www.smsik.pl/api/v1/openapi.json) · [Przykłady SMS API](https://www.smsik.pl/sms-api)

## Dane do odbioru integracji

Potrzebny jest eksport aktualnej specyfikacji albo fragment dokumentacji z panelu. Możesz usunąć ze zrzutów klucz API, numery telefonów i identyfikatory konta. [Dokumentacja w panelu SMSIK](https://www.smsik.pl/dashboard/developer/docs)

- Schemat odpowiedzi POST dla przyjęcia, odrzucenia, limitów i braku środków.
- Formaty odpowiedzi statusu, salda i użycia oraz zasady paginacji i odczytu kursora.
- Webhooki z przykładami zdarzeń, identyfikatorami, polem czasu, podpisem i zakresem podpisywanych danych.
- Okres i zakres idempotencji oraz zachowanie po powtórzeniu tego samego identyfikatora.
- Zasady wyceny segmentów i ewentualne wyjątki dla numerów lub typów wiadomości. [Cennik SMSIK](https://www.smsik.pl/cennik)

Publiczne OpenAPI potwierdza ścieżki statusu, salda i użycia, lecz ich odpowiedzi nie mają w nim kompletnego schematu. Adapter SMSIK obsługuje wysyłkę, kontrolę połączenia i podpisane webhooki statusu. Polling i odczyt danych finansowych wymagają dodatkowych schematów. Tryb Mock potwierdza kolejkę i doręczenie bez konta dostawcy.

Domyślna reguła odbiorcy odpowiada polskim numerom komórkowym z obecnego opisu SMSIK. Adresat w formacie E.164 ma `+48` i dziewięć cyfr, z pierwszą cyfrą 5, 6, 7 albo 8. Dodatkowe zakresy blokowane ustawisz w panelu. [Zakres obsługiwanych numerów SMSIK](https://www.smsik.pl/cennik)

## Konfiguracja w panelu

1. Utwórz klucz API w panelu SMSIK i poczekaj na jego aktywację.
2. W bramce otwórz **Dostawcy → SMSIK → Konfiguracja**. Wklej klucz, podaj cenę segmentu w groszach, zaznacz **Dostawca aktywny** i zapisz. Zachowaj adres bazowy SMSIK zgodny z OpenAPI.
3. Kliknij **Sprawdź połączenie**. W sekcji **Test wysyłki** wybierz aplikację, wpisz własny numer E.164 i treść, potwierdź płatną wysyłkę i kliknij **Wyślij testowy SMS**. Wynik przyjęcia sprawdzisz w historii bramki, a doręczenie w panelu SMSIK.
4. Aby uruchomić normalną wysyłkę, w **Ustawieniach** zaznacz **Wysyłka z aplikacji włączona**, odznacz **Symulacja** i zapisz.

Klucz wklejony w panelu jest szyfrowany kluczami bramki. Zapis z pustym polem zachowuje aktualny klucz. Aby go wymienić, wklej nowy klucz i zapisz dostawcę.

## Statusy z webhooka

1. W bramce otwórz **Dostawcy → SMSIK → Konfiguracja** i skopiuj adres webhooka. Adres HTTPS musi prowadzić z internetu do bramki.
2. W SMSIK utwórz webhook pod tym adresem i wybierz zdarzenia `sms.sent`, `sms.delivered` i `sms.failed`.
3. Z panelu SMSIK skopiuj sekret podpisu, wklej go w bramce w polu **Sekret webhooka z SMSIK** i zapisz dostawcę.

Bramka sprawdza podpis HMAC na treści żądania, a zdarzenie wiąże z wiadomością przez ID SMSIK. Wpisy bez tego ID, w tym wcześniejsze niejednoznaczne wysyłki, nie są dopasowywane po samym numerze telefonu. [Format zdarzeń i podpis SMSIK](https://www.smsik.pl/poradnik/sms-api-dla-developerow#7-webhooks)

## Istniejąca konfiguracja serwerowa

1. Ustaw `Gateway__Credentials__smsik__ApiKey` w katalogu plików sekretów bramki. Nazwa `smsik` jest referencją skonfigurowaną w panelu. Użyj nazwy zgodnej z własnym wpisem dostawcy.
2. W środowisku testowym przygotuj aktualne `Gateway:Smsik:AllowedHosts`, bazowy URL oraz zweryfikowane prefiksy. Ustaw taryfę segmentu i budżet w groszach. W panelu można wybrać priorytet oraz sprawdzić połączenie.
3. Po potwierdzeniu kontraktu ustaw `SMS_GATEWAY_SMSIK_CONTRACT_APPROVED=true` i `SMS_GATEWAY_ALLOW_LIVE_PROVIDERS=true` w tym środowisku. Włącz wpis SMSIK oraz wyłącz tryb symulacji w panelu.
4. Przy kluczu z konfiguracji serwera test administratora korzysta z ustawień `Gateway:AllowLiveTest=true` i `Gateway:AdminTestRecipient` z zatwierdzonym numerem E.164. Wklejenie klucza w panelu przełącza dostawcę na konfigurację z panelu.

Zlecenie z timeoutem, odpowiedzią usterki serwera albo niepoprawnym potwierdzeniem zachowuje stan `Unknown`. Bramkę można uzgodnić ze stanem dostawcy po uzyskaniu potwierdzonego kontraktu. Rezerwacja pozostaje przy niejednoznacznym wyniku, a wysyłka nie przechodzi automatycznie na innego dostawcę.

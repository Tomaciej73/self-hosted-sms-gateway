# Stan prac

Ostatnia aktualizacja: 9 grudnia 2026 r.

- [x] Etap 0. Oba checkouty na main były czyste. git pull --ff-only zakończył się pomyślnie. Zweryfikowano aktualne źródła i klienta KoleoWatch. Decyzje są w [architekturze](architecture.md).
- [x] Etap 1. Solution, projekty modularne, Blazor SSR, healthcheck, MIT, Dockerfile i Compose. dotnet test: 5 testów pozytywnych. WSL ma Docker, Compose i Buildx.
- [x] Etap 2. Modele, indeksy, klucze obce, migracja EF Core i inicjalizacja SQLite. Test migracji i idempotencji per aplikacja, 7/7 testów.
- [x] Etap 3. Dodano interfejs ISmsProvider, capability, rejestr, wybór i deterministycznego dostawcę Mock. Testy 9/9.
- [x] Etap 4, zweryfikowana część. Wysyłka SMSIK korzysta z publicznego OpenAPI i kontrolowanego transportu HTTPS. HTTP 429 uwzględnia Retry-After. Nieznane wyniki pozostają niejednoznaczne. Testy na mocku HTTP 21/21. Funkcje bez schematu pozostają wyłączone.
- [ ] Następny krok: etap 5, trwała kolejka, dzierżawy i ponawianie.
- [ ] Odbiór SMSIK. Administrator dostarcza schematy odpowiedzi statusu, salda i użycia oraz dokumentację webhooków i okna idempotencji. Kontrolowana rzeczywista wysyłka wymaga jego zgody.

Środowisko produkcyjne pozostaje poza zakresem prac lokalnych.

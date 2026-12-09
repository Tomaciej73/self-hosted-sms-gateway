# SMS Gateway

Samodzielna bramka SMS z API REST, panelem Blazor SSR i obsługą wielu dostawców. Backend działa na .NET 10 i SQLite.

- [Architektura i źródła kontraktów](docs/architecture.md)
- [Plan i kryteria odbioru](docs/plan.md)
- [Stan prac](docs/progress.md)

Uruchomienie lokalne i testy:

```powershell
dotnet test
dotnet run --project src/SmsGateway.Web
```

# Przykłady integracji REST

Przykłady uruchamiaj na instancji Mock. Przekaż konfigurację przez środowisko procesu. Ustaw `SMS_GATEWAY_URL` na adres bramki z HTTPS, `SMS_GATEWAY_API_KEY` na klucz aplikacji, `SMS_RECIPIENT` na numer E.164, `SMS_TEXT` na treść i `SMS_IDEMPOTENCY_KEY` na trwały identyfikator tego zlecenia. Ponowienie tego samego zlecenia używa tej samej wartości klucza.

## cURL

Zapisz w prywatnym pliku JSON pola `recipient` i `message`. Przekaż ścieżkę w `SMS_PAYLOAD_FILE`.

```bash
curl --fail-with-body --request POST \
  --header @- \
  --data-binary "@$SMS_PAYLOAD_FILE" \
  "${SMS_GATEWAY_URL%/}/api/v1/messages" <<HEADERS
Content-Type: application/json
X-API-Key: $SMS_GATEWAY_API_KEY
Idempotency-Key: $SMS_IDEMPOTENCY_KEY
HEADERS
```

Po przyjęciu odczytaj identyfikator odpowiedzi i zachowaj go w `SMS_MESSAGE_ID`.

```bash
curl --fail-with-body --header @- \
  "${SMS_GATEWAY_URL%/}/api/v1/messages/$SMS_MESSAGE_ID" <<HEADERS
X-API-Key: $SMS_GATEWAY_API_KEY
HEADERS
```

## Node.js

```js
const response = await fetch(new URL('/api/v1/messages', process.env.SMS_GATEWAY_URL), {
  method: 'POST',
  headers: {
    'Content-Type': 'application/json',
    'X-API-Key': process.env.SMS_GATEWAY_API_KEY,
    'Idempotency-Key': process.env.SMS_IDEMPOTENCY_KEY,
  },
  body: JSON.stringify({
    recipient: process.env.SMS_RECIPIENT,
    message: process.env.SMS_TEXT,
  }),
})
if (!response.ok) throw new Error('Bramka SMS zwróciła HTTP ' + response.status)
const { id, status } = await response.json()
console.log({ id, status })
```

## C#

```csharp
using System.Net.Http.Json;

static string Setting(string name) =>
    Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException(name);

using var http = new HttpClient { BaseAddress = new Uri(Setting("SMS_GATEWAY_URL")) };
using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/messages")
{
    Content = JsonContent.Create(new
    {
        recipient = Setting("SMS_RECIPIENT"),
        message = Setting("SMS_TEXT")
    })
};
request.Headers.Add("X-API-Key", Setting("SMS_GATEWAY_API_KEY"));
request.Headers.Add("Idempotency-Key", Setting("SMS_IDEMPOTENCY_KEY"));
using var response = await http.SendAsync(request);
response.EnsureSuccessStatusCode();
var message = await response.Content.ReadFromJsonAsync<Receipt>();
Console.WriteLine(message?.Id);

record Receipt(Guid Id, string Status);
```

## Python

```python
import json
import os
from urllib.request import Request, urlopen

request = Request(
    os.environ["SMS_GATEWAY_URL"].rstrip("/") + "/api/v1/messages",
    json.dumps({
        "recipient": os.environ["SMS_RECIPIENT"],
        "message": os.environ["SMS_TEXT"],
    }).encode(),
    headers={
        "Content-Type": "application/json",
        "X-API-Key": os.environ["SMS_GATEWAY_API_KEY"],
        "Idempotency-Key": os.environ["SMS_IDEMPOTENCY_KEY"],
    },
    method="POST",
)
with urlopen(request, timeout=10) as response:
    receipt = json.load(response)
    print(receipt["id"], receipt["status"])
```

Obsługę błędów, paginację i statusy opisuje [kontrakt API](api.md).

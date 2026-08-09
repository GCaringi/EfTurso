# Turso.Sample.Api

Demo **ASP.NET Core (minimal API + Swagger)** del provider `Turso.EntityFrameworkCore`:
un piccolo e-commerce con tutte e quattro le cardinalità, CRUD completo per ogni
entità, `GetById` e filtri di base. Le query vivono nei `Services` (il `DbContext`
è iniettato direttamente — niente repository pattern).

## Modello dati

| Relazione | Entità |
|---|---|
| 1:1 | `Customer` ↔ `CustomerProfile` (FK univoca su `CustomerProfile.CustomerId`) |
| 1:n | `Customer` → `Order` |
| n:1 | `Order` → `Customer` (stessa relazione vista dal lato "n") |
| n:n | `Order` ↔ `Product` attraverso la join entity `OrderItem` (PK composita + payload quantità/prezzo) |

## Prerequisiti

- .NET 10 SDK + `dotnet-ef` 10.x (`dotnet tool install --global dotnet-ef`)
- Un database [Turso Cloud](https://turso.tech) e il suo auth token

## Esecuzione

```shell
# 1) Credenziali — scegline uno:

# a) variabili d'ambiente
export TURSO_URL=https://<database>-<organization>.turso.io
export TURSO_TOKEN=IL_TUO_TOKEN

# b) appsettings.json / appsettings.local.json
# {
#   "Turso": { "Url": "https://<database>-<organization>.turso.io", "Token": "IL_TUO_TOKEN" }
# }
# (oppure ConnectionStrings:Turso con la stringa completa)

# 2) Crea le tabelle dal database (migration InitialCreate)
dotnet ef database update --project samples/Turso.Sample.Api

# 3) Avvia l'API: applica le migration residue e inserisce i dati demo
#    (solo se il DB è vuoto; disattivabile con Seed:Enabled=false)
dotnet run --project samples/Turso.Sample.Api
```

Swagger UI: <http://localhost:5099/swagger>

Per rigenerare la migration da zero (dopo modifiche al modello):

```shell
dotnet ef migrations add <NomeMigration> --project samples/Turso.Sample.Api
```

## Endpoint principali

- `/api/customers` — CRUD + `?search=` (nome/cognome/email) + `/{id}` (Include profilo 1:1 e conteggio ordini) + `/{id}/orders` (1:n)
- `/api/profiles` — CRUD del profilo (1:1, un solo profilo per cliente → 409 se duplicato)
- `/api/orders` — CRUD + filtri `?customerId=&status=&from=&to=`; `/{id}` Include righe e prodotti (n:n); `by-product/{productId}` (lato Product della n:n)
- `/api/orders/{orderId}/items` — CRUD delle righe (aggiornano stock e totale dell'ordine)
- `/api/products` — CRUD + filtri `?search=&minPrice=&maxPrice=&inStockOnly=`

Nota: i confronti su `decimal` funzionano su Turso Cloud perché il provider riscrive
le query con `CAST(AS REAL)` (vedi `TursoSqlTranslatingExpressionVisitor`).

Semplificazioni demo: la gestione dello stock non è transazionale rispetto ad accessi
concorrenti (in produzione servirebbe un aggiornamento atomico o una transazione);
quantità negative o prodotti duplicati nella stessa richiesta vengono rifiutati (409).

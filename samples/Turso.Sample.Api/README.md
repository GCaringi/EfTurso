# Turso.Sample.Api

Demo **ASP.NET Core (minimal API + Swagger)** of the `Turso.EntityFrameworkCore` provider:
a small e-commerce app with all four cardinalities, full CRUD for every entity,
`GetById`, and basic filters. Queries live in the `Services` (the `DbContext` is
injected directly — no repository pattern).

## Data model

| Relationship | Entities |
|---|---|
| 1:1 | `Customer` ↔ `CustomerProfile` (unique FK on `CustomerProfile.CustomerId`) |
| 1:n | `Customer` → `Order` |
| n:1 | `Order` → `Customer` (same relationship seen from the "n" side) |
| n:n | `Order` ↔ `Product` through the `OrderItem` join entity (composite PK + quantity/price payload) |

## Prerequisites

- .NET 10 SDK + `dotnet-ef` 10.x (`dotnet tool install --global dotnet-ef`)
- A [Turso Cloud](https://turso.tech) database and its auth token

## Running it

```shell
# 1) Credentials — pick one:

# a) environment variables
export TURSO_URL=https://<database>-<organization>.turso.io
export TURSO_TOKEN=YOUR_TOKEN

# b) appsettings.json / appsettings.local.json
# {
#   "Turso": { "Url": "https://<database>-<organization>.turso.io", "Token": "YOUR_TOKEN" }
# }
# (or ConnectionStrings:Turso with the full connection string)

# 2) Create the tables in the database (InitialCreate migration)
dotnet ef database update --project samples/Turso.Sample.Api

# 3) Start the API: applies any remaining migrations and seeds demo data
#    (only if the DB is empty; disable with Seed:Enabled=false)
dotnet run --project samples/Turso.Sample.Api
```

Swagger UI: <http://localhost:5099/swagger>

To regenerate the migration from scratch (after model changes):

```shell
dotnet ef migrations add <MigrationName> --project samples/Turso.Sample.Api
```

## Main endpoints

- `/api/customers` — CRUD + `?search=` (first name/last name/email) + `/{id}` (Include of the 1:1 profile and order count) + `/{id}/orders` (1:n)
- `/api/profiles` — profile CRUD (1:1, one profile per customer → 409 if duplicated)
- `/api/orders` — CRUD + `?customerId=&status=&from=&to=` filters; `/{id}` Include of line items and products (n:n); `by-product/{productId}` (Product side of the n:n)
- `/api/orders/{orderId}/items` — line item CRUD (updates order stock and total)
- `/api/products` — CRUD + `?search=&minPrice=&maxPrice=&inStockOnly=` filters

Note: comparisons on `decimal` work against Turso Cloud because the provider rewrites
those queries with `CAST(AS REAL)` (see `TursoSqlTranslatingExpressionVisitor`).

Demo simplifications: stock management isn't transactional against concurrent access
(production would need an atomic update or a transaction); negative quantities or
duplicate products in the same request are rejected (409).

# Quotes API

A REST API for reading, searching and collecting quotes. Anyone can read quotes; signed-in users can add quotes and build their own collections.

Built with ASP.NET Core (.NET 10) minimal APIs and SQL Server, and hosted on Azure Container Apps. The front end is [QuotesUI](https://github.com/Gondalwad/QuotesUI).

**What changed lately:** see [recentchanges.md](recentchanges.md).

## How it fits together

```
Browser -> QuoteUI (Azure Static Web Apps)
   \----> Gateway (Azure Function) -> Quotes API (Container App) -> Azure SQL
```

In production the API accepts `/api` requests only from the gateway, which proves its identity with a managed identity token. `/health` stays open.

## Run it locally

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download), a SQL Server database, and Docker for the integration tests.

1. Store the two required secrets outside the repository:

   ```bash
   dotnet user-secrets set "ConnectionStrings:DefaultConnection" "<your local connection string>"
   dotnet user-secrets set "Jwt:SigningKey" "<base64 key of at least 32 bytes>"
   ```

   `openssl rand -base64 32` creates a suitable key.

2. Create the tables in your **local** database:

   ```bash
   dotnet ef database update --project QuotesApi.csproj --connection "<your local connection string>"
   ```

3. Optional: start Redis, the second level of the quote list cache. Without it the API still works:

   ```bash
   docker run -d --name quotes-redis -p 127.0.0.1:6379:6379 redis:7-alpine
   ```

4. Start the API:

   ```bash
   dotnet run --project QuotesApi.csproj --launch-profile http
   ```

   It listens on `http://localhost:5012`. Try `http://localhost:5012/health`.

## Endpoints

| Method and path | Who can call it | Purpose |
|---|---|---|
| `GET /api/quotes` | Anyone | List quotes: `page`, `size` (1 to 100), `search`, `author` |
| `GET /api/quotes/{id}` | Anyone | One quote |
| `POST /api/quotes` | Signed in | Add a quote |
| `DELETE /api/quotes/{id}` | The quote's owner | Delete a quote. The row is kept (`IsDeleted`), but no endpoint returns it |
| `GET /api/collections` | Signed in | Your collections |
| `GET /api/collections/{id}` | The collection's owner | One collection with its quotes |
| `POST /api/collections` | Signed in | Create a collection |
| `DELETE /api/collections/{id}` | The collection's owner | Delete a collection |
| `POST /api/collections/{id}/items` | The collection's owner | Add a quote to it (at most 50) |
| `DELETE /api/collections/{id}/items/{quoteId}` | The collection's owner | Remove a quote from it |
| `POST /api/auth/register` | Anyone | Create an account and publish a registration event |
| `POST /api/auth/login` | Anyone | Sign in |
| `POST /api/auth/refresh` | Refresh cookie | Get a new access token |
| `POST /api/auth/logout` | Anyone | Sign out |
| `GET /health` | Anyone | Is the API running? |

`search` finds text anywhere in the author or quote. `author` matches the whole name. Both ignore upper and lower case, and blank means "no filter".

### Input rules

| Input | Rule |
|---|---|
| Password | 8 characters to 72 bytes (BCrypt ignores anything longer) |
| Author, collection name | Letters of any language, digits, spaces and `. , ' ’ - & ( )`. Author: up to 100 characters. Collection name: 3 to 80. |
| Quote text | Up to 1,000 characters, no control characters |
| Search | Up to 100 characters, no control characters |

Most errors use the standard [problem details](https://www.rfc-editor.org/rfc/rfc9457) JSON format. Some, mainly from register and login, are a plain JSON string or have no body. When the database is unavailable the API returns 503 with `Retry-After`.

## Signing in

There are two ways to sign in: email and password, or a Microsoft token. Every work, school and personal Microsoft account (such as Outlook.com) is accepted. Setting `Entra:AllowAnyAccount` to `false` limits it to our own directory. A Microsoft user and an email user are always separate users, even with the same email address.

This is how email and password works:

| Token | Lifetime | Where it is |
|---|---|---|
| Access token | 15 minutes | In the response body. Send it as `Authorization: Bearer <token>`. |
| Refresh token | 7 days | In the `quotes_refresh` cookie. It is HttpOnly, so scripts cannot read it. |

- **Refresh** replaces both tokens. The page calls it after a reload to stay signed in.
- **A refresh token is for one use.** Using an old one again signs out that whole login, because it may have been stolen. The exception is the first 30 seconds after it was replaced, so that two tabs can reload together.
- **`refresh` and `logout` need an `X-Quotes-Client` header** with any value. Other websites cannot send it, which prevents CSRF.
- Only hashes of refresh tokens are stored. They are deleted 30 days after they expire.

## Settings

Set these in `appsettings.json`, user secrets or environment variables (`Jwt__SigningKey` instead of `Jwt:SigningKey`).

| Setting | Default | Meaning |
|---|---|---|
| `ConnectionStrings:DefaultConnection` | none, **secret** | SQL Server connection string |
| `Jwt:SigningKey` | none, **secret** | Base64 key, at least 32 bytes |
| `Jwt:AccessTokenLifetime` | 15 minutes | |
| `Entra:AllowAnyAccount` | `true` | Accept every Microsoft account, not only those in our own directory |
| `Jwt:RefreshTokenLifetime` | 7 days | |
| `Jwt:RefreshTokenReuseGrace` | 30 seconds | How long a replaced refresh token still works |
| `RefreshCookie:SameSite` | `None` | See below |
| `RefreshCookie:Partitioned` | `true` | See below |
| `RateLimiting:Login`, `Register`, `Refresh` | 60, 20, 120 a minute | Limits per IP address |
| `Email:Provider` | `None` | `None`, `Smtp` (local test inbox) or `Acs` (Azure). See [Email](#email) |
| `Email:SenderAddress`, `Email:AcsEndpoint` | empty | Required for `Acs` |
| `Email:AppUrl` | empty | The UI's address, for the button in the email |
| `ServiceBus:FullyQualifiedNamespace` | empty | Turns on registration events, the welcome email and the audit. See [Service Bus](#service-bus) |
| `ServiceBus:ConsumersPerSubscription` | 2 | Competing consumers per subscription, in each app instance |
| `Redis:ConnectionString` | empty (local: `127.0.0.1:6379`) | Second level of the quote list cache. Empty: memory only |
| `Resilience:EntraKeys` | 200 ms, 2 s, 7 s, 15 s | `RetryDelay`, `AttemptTimeout`, `TotalTimeout` and `BreakDuration` for downloading Microsoft's signing keys |
| `Gateway:Required` | `false` | `true` in production: only the gateway may call `/api` |
| `KeyVault:VaultUri` | empty | Reads settings from Azure Key Vault when set |
| `ApplicationInsights:ConnectionString` | empty | Sends logs and traces to Azure when set |

**Moving to a custom domain:** the UI and the gateway are on different sites today, so some browsers may block the refresh cookie. When both are under one domain, such as `app.example.com` and `api.example.com`, set `RefreshCookie:SameSite` to `Strict` and `RefreshCookie:Partitioned` to `false`.

## Service Bus

Registering saves a `UserRegistered` event in the `OutboxMessages` table, together with the user. `OutboxRelay` then publishes it to the `user-registered` topic. Two workers in the API read it, each from its own subscription. [Messaging/WHY.md](Messaging/WHY.md) explains the design.

| Subscription | Worker | Does |
|---|---|---|
| `email-notification` | `EmailWorker` | Sends the welcome email |
| `audit-events` | `AuditWorker` | Adds a row to `RegistrationAudits` |

Without a namespace the API still works, but no events, emails or audit rows are created.

**Before the first use** on Azure SQL, run [add-service-bus-tables.sql](scripts/sql/add-service-bus-tables.sql).

**Create the namespace** (Standard tier, which has an hourly price even when idle) and let the API's managed identity use it:

```bash
az deployment group create -g <resource group> -f infra/modules/servicebus.bicep \
  -p namespaceName=quotes-api principalId=<principal ID of the API's managed identity>
```

Then set `ServiceBus__FullyQualifiedNamespace=quotes-api.servicebus.windows.net` on the container app. There is no connection string: the namespace accepts only Entra identities. To use it from your own machine, run the same command with your own user's object ID and `principalType=User`.

## Email

New users get a welcome email, sent by `EmailWorker` when it receives the registration event. It needs [Service Bus](#service-bus).

**Locally**, emails go to [Mailpit](https://mailpit.axllent.org), a test inbox that delivers nothing to real people. Start it, register a user and open `http://localhost:8025`:

```bash
docker run --rm -p 1025:1025 -p 8025:8025 axllent/mailpit
```

Without Mailpit everything else still works, but each email fails 10 times, over about 20 minutes, and lands in the dead-letter queue. To avoid that, set `Email:Provider` to `None`.

**In Azure**, email stays off until you do this once:

1. Create the email resources and let the API's managed identity use them. This changes nothing else:

   ```bash
   az deployment group create -g <resource group> -f infra/modules/email.bicep \
     -p namePrefix=<unique name> apiPrincipalId=<principal ID of the API's managed identity> \
     --query properties.outputs
   ```

2. Set the two outputs on the container app:

   ```bash
   az containerapp update -n quotes-api -g <resource group> --set-env-vars \
     Email__Provider=Acs Email__AcsEndpoint=<endpoint> \
     Email__SenderAddress=<senderAddress> Email__AppUrl=<UI address>
   ```

The free `azurecomm.net` sender address has a low sending limit. A higher one needs your own domain.

## Tests

```bash
dotnet test Quotes.Tests.Unit         # seconds
dotnet test Quotes.Tests.Integration  # several minutes, needs Docker
```

The integration tests run the real API against SQL Server 2022 in Docker, with a new database for every test. The Service Bus tests use Microsoft's emulator, also in Docker. GitHub also requires 80% line coverage.

## Deployment

Every push to `main` runs the tests and then waits for approval in the `production` environment. After approval, [ci.yml](.github/workflows/ci.yml) builds the image, releases it and checks it through the gateway. If a step fails, it puts the previous image back.

- **Database changes are not automatic.** Run the script from [scripts/sql](scripts/sql) on Azure SQL before you merge.
- **Do not run `azd up` or `azd provision`** without setting `SQL_CONNECTION_STRING` and comparing `infra/` with the live setup first.

## Project layout

| Folder | Contents |
|---|---|
| `Extensions/` | Endpoints and service registration |
| `Features/Collections/` | Collection commands and queries |
| `Repositories/`, `Data/` | Database access: EF Core, and Dapper for the quote list |
| `Models/` | Quote, collection, user and refresh token |
| `Service/` | Tokens, the refresh cookie and token cleanup |
| `Messaging/` | Service Bus: the registration event, outbox relay, publisher, shared consumer and audit worker |
| `Emailer/` | Email templates, email worker and senders |
| `Validators/` | Input rules |
| `Middleware/`, `Authorization/` | Gateway check, error handling and ownership rules |
| `Migrations/`, `scripts/sql/` | Database changes: EF Core, and scripts for Azure SQL |
| `infra/` | Azure resources (Bicep) |
| `Quotes.Tests.Unit/`, `Quotes.Tests.Integration/` | Tests |

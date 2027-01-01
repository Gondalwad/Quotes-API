# Recent changes

Newest first. For how the API works now, see the [README](README.md).

## 1 January 2027

### Resilience against failing services

- **Microsoft sign-in keys:** the download now has a bulkhead, timeouts, retries (never for a `POST`) and a circuit breaker. Before, it had none. `EntraKeysResilienceTests` shows the circuit opening and recovering.
- **Welcome email:** the same four, but only a 429 is retried, because after other errors the email may have been sent.
- **Database:** short outages and deadlocks are retried, but only when nothing can have been saved. If that is not enough, the API returns 503 with `Retry-After` instead of 500.
- **Service Bus:** a failing message is tried 10 times over about 20 minutes, instead of 5 times in about a minute. An email that Azure refuses as invalid goes to the dead-letter queue at once.
- **Before deploying:** `maxDeliveryCount` changed in `infra/modules/servicebus.bicep`. Until that is deployed, messages still get 5 deliveries.

## 31 December 2026

### Hybrid cache for the quote list

- **Before:** every `GET /api/quotes` read the database.
- **Now:** each page is kept in memory for 1 minute and in Redis for 30 minutes. Adding or deleting a quote through the API clears all cached pages.
- **Stampede protection:** simultaneous requests for the same uncached page share one database query.
- **Redis is optional:** without `Redis:ConnectionString`, or when Redis is down, the API still works.
- Quotes changed directly in the database can take up to 30 minutes to show.
- **One instance only:** a second running instance could keep showing an old list from Redis for up to 30 minutes.

### Soft delete for quotes

- **Before:** deleting a quote removed its row.
- **Now:** the row stays, with `IsDeleted` set. Lists, single quotes and collections leave it out, and a second delete returns 404.
- **Before deploying:** run `scripts/sql/add-quote-is-deleted.sql` on Azure SQL. Without the column every quote request fails.

## 30 December 2026

### Sign in with any Microsoft account

- **Before:** only Microsoft accounts from our own directory were accepted.
- **Now:** every work, school and personal Microsoft account is (`Entra:AllowAnyAccount`).
- The UI gateway must still come from our own directory.

### Transactional outbox

- **Before:** registration saved the user and then published the event. A crash or a Service Bus outage in between lost the event.
- **Now:** the user and the event are saved in one transaction, and `OutboxRelay` publishes the event. It keeps trying until that works, also after a restart.
- **Faster:** registration no longer waits for Service Bus.
- **Namespace:** the Service Bus namespace is now `quotes-api`.
- **Welcome email in production:** the live app now has the Service Bus and Azure Communication Services settings, so emails start with the next release.
- **Before deploying:** run `scripts/sql/add-service-bus-tables.sql` on Azure SQL. Without the `OutboxMessages` table every registration fails.

## 29 December 2026

### Registration events on Azure Service Bus

- **Before:** registration put the welcome email in an in-memory queue, and a crash lost what was in it.
- **Now:** registration publishes a `UserRegistered` event to the `user-registered` topic. `EmailWorker` sends the email and the new `AuditWorker` stores the registration in `RegistrationAudits`.
- **Competing consumers:** 2 per subscription in each app instance (`ServiceBus:ConsumersPerSubscription`).
- **No double handling:** each handled `MessageId` is stored in `ProcessedMessages`, in the same transaction as the work.
- **Dead-letter queue:** an unreadable message goes there at once. A message that keeps failing goes there after 5 deliveries.
- **Graceful shutdown:** current messages get 10 seconds per worker to finish. Unfinished ones are delivered again.
- **Before deploying:** run `scripts/sql/add-service-bus-tables.sql` on Azure SQL. Without a namespace nothing is published and no welcome email is sent.
- **Removed settings:** `Email:RetryDelay` and `Email:ShutdownDrainTimeout`. Their replacements are in the `ServiceBus` section.
- **Design:** [Messaging/WHY.md](Messaging/WHY.md).

## 28 December 2026

### Welcome email

- **Before:** nothing was sent after registering.
- **Now:** a new user gets a welcome email. `POST /api/auth/register` works as before, with the same responses.
- **Sent in the background:** registration only adds the email to a queue. `EmailWorker`, a `BackgroundService`, sends it, so a slow or failing email service cannot delay or break registration.
- **Retries:** each email is tried 3 times, then logged and dropped.
- **Graceful shutdown:** queued emails are still sent, for up to 15 seconds. Then the cancellation token stops the worker and the number of unsent emails is logged.
- **Can be lost:** the queue is in memory, so a crash loses the emails in it.
- **Templates:** all emails share a header and footer. A new email only needs a new class in `Emailer/Html/Bodies/`.
- **Off by default:** production sends nothing until the `Email` settings are set. See "Email" in the [README](README.md#email).
- **Design:** [Emailer/WHY.md](Emailer/WHY.md) compares `IHostedService`, `BackgroundService` and Hangfire.

## 27 December 2026

### Refresh token in an HttpOnly cookie

- **Before:** the refresh token was in the JSON response, and the UI did not use it. Reloading the page signed the user out.
- **Now:** login and refresh put it in the `quotes_refresh` cookie, which scripts cannot read. The UI uses it to stay signed in after a reload.
- **Changed for clients:**
  - `refresh_token` is no longer in any response, and `refresh` and `logout` no longer read it from the body.
  - Login and refresh now also return `email`.
  - `refresh` and `logout` need an `X-Quotes-Client` header (CSRF protection).
  - Without a cookie, `refresh` returns 401 and `logout` returns 204. Both used to return 400.
- **Two tabs can reload together:** a replaced refresh token still works for 30 seconds. After that, using it again signs out that login, as before.
- **Logout** now ends every token of that login. Other devices stay signed in.
- The refresh limit went from 60 to 120 a minute, because every page load by a signed-in user now uses one.

## 26 December 2026

### Input validation

- Passwords can be at most 72 bytes, because BCrypt ignores the rest. Existing longer passwords still work.
- Author, quote text, search, email and collection name have length and character rules.
- An author over 100 characters now gets a clear 400 error instead of failing in the database.
- New `author` filter on `GET /api/quotes`.

### Security

- Login, register and refresh are rate limited per IP address, never per email, so nobody can lock out another user.
- The API uses the client IP sent by the gateway only when the gateway proves its identity.
- Unknown emails take as long to check as wrong passwords, so login does not reveal who has an account.
- Quote responses no longer include `ownerId` and `ownerIssuer`.
- Updated `Microsoft.Bcl.Cryptography`, which had a known vulnerability.
- `quotes.db` and `refresh.json` are no longer tracked in Git.

### Efficiency

- Collections have an index on their owner. On Azure SQL this is `scripts/sql/add-collection-owner-index.sql`, which has been applied.
- The quote list query contains only the filters in use.
- Deleting a quote reads it once instead of three times.
- JWT signing credentials are reused.
- Refresh tokens are deleted 30 days after they expire.

### Deployment

- Merging to `main` can now deploy the API, after approval in GitHub, with a check and an automatic rollback.
- The Azure template uses a SQL Server connection string instead of SQLite.

# Recent changes

Newest first. For how the API works now, see the [README](README.md).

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

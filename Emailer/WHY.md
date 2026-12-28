# Why the welcome email is sent in the background

Sending an email means calling another service, which can be slow or down. A user who registers should not wait for that, and their registration should not fail because of it.

```
POST /api/auth/register -> save user -> EmailQueue -> 201 Created
                                            |
                                       EmailWorker -> IEmailSender -> Azure or Mailpit
```

- **`EmailQueue`** is an in-memory `Channel` with room for 100 emails. If it is full, the email is dropped and logged, and registration still succeeds.
- **`EmailWorker`** is a `BackgroundService` that sends one email at a time. It tries each one 3 times, then logs the error and moves on.

BCrypt also makes registration slow, but it stays in the request: the UI signs in straight afterwards, so the account must be complete by then.

## Graceful shutdown

1. The web server stops first, so no new emails are added.
2. `EmailWorker.StopAsync` closes the queue. `ExecuteAsync` keeps sending until it is empty.
3. After 15 seconds (`Email:ShutdownDrainTimeout`), `stoppingToken` is cancelled. That stops the send in progress, and the number of unsent emails is logged.

Only passing `stoppingToken` to the loop would not be enough: it is cancelled as soon as shutdown starts, so every queued email would be lost.

`EmailWorkerTests` covers each of these steps.

## IHostedService, BackgroundService or Hangfire?

| | `IHostedService` | `BackgroundService` | Hangfire |
|---|---|---|---|
| What it is | An interface: `StartAsync` and `StopAsync` | A base class that implements `IHostedService` for you | A library with its own job storage |
| You write | Starting, tracking and stopping the task | One method, `ExecuteAsync(stoppingToken)` | An ordinary method, plus a schedule |
| Shutdown | Entirely up to you | Cancels `stoppingToken`, then waits for `ExecuteAsync` | Cancels the job's token; an interrupted job runs again later |
| After a crash | Work in memory is lost | Work in memory is lost | Jobs are still in the database |
| Retries | Write your own | Write your own | Built in |
| Schedules | Write your own timer | Write your own loop | Cron, remembered across restarts |
| Several servers | Each one runs it | Each one runs it | Servers share the jobs |
| Cost | None | None | A package, database tables and constant polling |
| Best for | Short work at startup or shutdown | A loop that runs as long as the app | Scheduled work, and work that must not be lost |

**The queue uses `BackgroundService`** because draining it is one long loop. A lost welcome email is acceptable, so it does not need Hangfire's storage.

**Scheduled work here is `RefreshTokenCleanupService`**, also a `BackgroundService`. It runs 5 minutes after startup and then every 24 hours, so every restart resets its schedule. That is harmless, because the next run deletes whatever is left. With Hangfire it would run at a fixed time:

```csharp
RecurringJob.AddOrUpdate<RefreshTokenCleanup>(
    "refresh-token-cleanup",
    job => job.DeleteExpiredAsync(CancellationToken.None),
    Cron.Daily(3));
```

**Move to Hangfire when** an email must not be lost (such as a password reset), or when jobs need exact times or a dashboard.

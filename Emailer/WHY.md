# Why the welcome email is sent in the background

Sending an email means calling another service, which can be slow or down. A user who registers should not wait for that, and their registration should not fail because of it.

`EmailWorker` sends the email when it receives the registration event from Service Bus. [Messaging/WHY.md](../Messaging/WHY.md) covers delivery, retries, duplicates and shutdown.

BCrypt also makes registration slow, but it stays in the request: the UI signs in straight afterwards, so the account must be complete by then.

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

**The Service Bus workers use `BackgroundService`** because they listen for as long as the app runs. Service Bus stores the messages and does the retries, so they do not need Hangfire's storage.

**Scheduled work here is `RefreshTokenCleanupService`**, also a `BackgroundService`. It runs 5 minutes after startup and then every 24 hours, so every restart resets its schedule. That is harmless, because the next run deletes whatever is left. With Hangfire it would run at a fixed time:

```csharp
RecurringJob.AddOrUpdate<RefreshTokenCleanup>(
    "refresh-token-cleanup",
    job => job.DeleteExpiredAsync(CancellationToken.None),
    Cron.Daily(3));
```

**Move to Hangfire when** jobs need exact times or a dashboard.

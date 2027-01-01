# How registration events work

```
POST /api/auth/register -> user + OutboxMessages row (one transaction)

OutboxRelay -> topic "user-registered"
                 |-- email-notification -> EmailWorker -> email
                 `-- audit-events       -> AuditWorker -> RegistrationAudits
```

## Outbox

The user and the event are saved in one transaction, so neither exists without the other. `OutboxRelay` publishes the event and then sets `SentAt`. If publishing fails, the row stays and is tried again, also after a restart.

- **No polling.** The relay looks at startup, after each registration and after a failure. Constant polling would stop the serverless database from pausing.
- **Several app instances.** The relay locks the row it is publishing, and the others skip it.
- **It can publish twice** if the app crashes between publishing and setting `SentAt`. The idempotency below handles that.
- **Without Service Bus** events are only logged and marked as sent, so turning it on later does not send old welcome emails.

Sent rows are not deleted yet.

## Topic and subscriptions

Each subscription gets its own copy of every event. Email and audit do **not** compete: if email fails, audit still succeeds.

## Competing consumers

Consumers compete when they read the **same** subscription. Service Bus locks each message for one of them. `ConsumersPerSubscription` starts that many in each app instance, and more instances simply add more competitors.

Several consumers in one process only add throughput. Surviving a crash without a pause takes at least two app instances.

## Idempotency

Service Bus delivers a message **at least** once, so a handler can see it again. `ProcessedMessages` has the primary key (`MessageId`, `Consumer`):

1. Begin a transaction and insert the key.
2. If the key exists, the message was already handled: complete it and stop.
3. Do the work, then commit the key and the work together.

If two consumers hold the same message, the second insert waits for the first transaction. If the work fails, the key is rolled back and the message can be tried again.

`MessageId` is `user-registered-{UserId}`. A random ID would be different each time the same registration is published, and duplicates would go unnoticed.

- **Audit** takes effect exactly once, because the row and the key are in one transaction.
- **Email** can be sent twice if the app crashes between sending and committing. An email cannot join a database transaction.

## Poison messages

| Problem | What happens |
|---|---|
| The body is not a valid event | Moved to the dead-letter queue at once, reason `InvalidMessage` |
| Handling keeps failing | Delivered 10 times with growing waits (about 20 minutes), then moved by Service Bus, reason `MaxDeliveryCountExceeded` |
| Azure refuses the email as invalid (400) | Moved to the dead-letter queue at once, reason `Rejected` |

Each subscription has its own dead-letter queue. Nothing reads them automatically: someone has to look, fix the cause and send the message again.

## Graceful shutdown

1. The consumers stop receiving, and current messages may finish.
2. After 10 seconds (`ServiceBus:ShutdownTimeout`) the remaining work is cancelled and rolled back.
3. Those messages were never completed, so Service Bus delivers them again.

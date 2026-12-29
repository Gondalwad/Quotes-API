#:package Azure.Messaging.ServiceBus@7.21.0
#:package Azure.Identity@1.21.0
#:property PublishAot=false
// Shows idempotency and the dead-letter queue on a real namespace, while the
// API is running. Signs in with "az login".
//
//   dotnet run demo.cs <namespace>.servicebus.windows.net duplicate <userId> <email>
//   dotnet run demo.cs <namespace>.servicebus.windows.net poison
//   dotnet run demo.cs <namespace>.servicebus.windows.net failing
//   dotnet run demo.cs <namespace>.servicebus.windows.net dlq

using Azure.Identity;
using Azure.Messaging.ServiceBus;

const string Topic = "user-registered";

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: demo.cs <namespace> duplicate <userId> <email> | poison | failing | dlq");
    return 1;
}

await using var client = new ServiceBusClient(args[0], new AzureCliCredential());

switch (args[1])
{
    // The same event as registration publishes, twice, with one MessageId.
    case "duplicate" when args.Length == 4:
        var userId = int.Parse(args[2]);
        for (var i = 0; i < 2; i++)
        {
            await SendAsync(new ServiceBusMessage(BinaryData.FromObjectAsJson(
                new { UserId = userId, Email = args[3], RegisteredAt = DateTimeOffset.UtcNow }))
            {
                MessageId = $"user-registered-{userId}"
            });
        }
        return 0;

    case "poison":
        await SendAsync(new ServiceBusMessage("this is not a UserRegistered event")
        {
            MessageId = $"poison-{DateTimeOffset.UtcNow:HHmmss}"
        });
        return 0;

    // A readable event that EmailWorker can never send. AuditWorker accepts it.
    case "failing":
        var id = Random.Shared.Next(1_000_000, int.MaxValue);
        await SendAsync(new ServiceBusMessage(BinaryData.FromObjectAsJson(
            new { UserId = id, Email = "not-an-address", RegisteredAt = DateTimeOffset.UtcNow }))
        {
            MessageId = $"user-registered-{id}"
        });
        return 0;

    // Peeking leaves the messages in the queue.
    case "dlq":
        foreach (var subscription in new[] { "email-notification", "audit-events" })
        {
            await using var receiver = client.CreateReceiver(Topic, subscription,
                new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });

            Console.WriteLine($"{subscription}/$deadletterqueue");
            foreach (var message in await receiver.PeekMessagesAsync(50))
            {
                Console.WriteLine($"  MessageId:     {message.MessageId}");
                Console.WriteLine($"  Reason:        {message.DeadLetterReason}");
                Console.WriteLine($"  Description:   {message.DeadLetterErrorDescription}");
                Console.WriteLine($"  DeliveryCount: {message.DeliveryCount}");
                Console.WriteLine($"  Body:          {message.Body}");
            }
        }
        return 0;

    default:
        Console.Error.WriteLine("Unknown command.");
        return 1;
}

async Task SendAsync(ServiceBusMessage message)
{
    await using var sender = client.CreateSender(Topic);
    await sender.SendMessageAsync(message);
    Console.WriteLine($"Sent {message.MessageId}");
}

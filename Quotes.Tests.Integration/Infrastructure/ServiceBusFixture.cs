using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Networks;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;
using Testcontainers.ServiceBus;

namespace Quotes.Tests.Integration.Infrastructure;

/// <summary>
/// Microsoft's Service Bus emulator and the SQL Server it needs, which also
/// holds the test databases. Every test takes its own topic, so tests never
/// see each other's messages.
/// </summary>
public sealed class ServiceBusFixture : IAsyncLifetime
{
    public const int MaxDeliveryCount = 3;
    private const int TopicCount = 12;
    private const string SqlPassword = "Str0ng!Passw0rd";

    private readonly string _configPath = Path.GetTempFileName();
    private readonly INetwork _network = new NetworkBuilder().Build();
    private readonly MsSqlContainer _sql;
    private readonly ServiceBusContainer _serviceBus;
    private int _topicsUsed;

    public ServiceBusFixture()
    {
        File.WriteAllText(_configPath, CreateConfig());

        _sql = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
            .WithNetwork(_network)
            .WithNetworkAliases("sql")
            .WithPassword(SqlPassword)
            .Build();

        _serviceBus = new ServiceBusBuilder("mcr.microsoft.com/azure-messaging/servicebus-emulator:latest")
            .WithAcceptLicenseAgreement(true)
            .WithMsSqlContainer(_network, _sql, "sql", SqlPassword)
            .WithConfig(_configPath)
            .Build();
    }

    public string ConnectionString => _serviceBus.GetConnectionString();

    public string TakeTopic()
    {
        var number = Interlocked.Increment(ref _topicsUsed);
        return number <= TopicCount
            ? $"topic-{number}"
            : throw new InvalidOperationException("Raise TopicCount: every test needs a topic.");
    }

    public string CreateDatabaseConnectionString() =>
        new SqlConnectionStringBuilder(_sql.GetConnectionString())
        {
            InitialCatalog = $"quotes_{Guid.NewGuid():N}"
        }.ConnectionString;

    public async Task InitializeAsync()
    {
        await _sql.StartAsync();
        await _serviceBus.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _serviceBus.DisposeAsync();
        await _sql.DisposeAsync();
        await _network.DisposeAsync();
        File.Delete(_configPath);
    }

    // The same subscriptions as infra/modules/servicebus.bicep.
    private static string CreateConfig()
    {
        object Subscription(string name) => new
        {
            Name = name,
            Properties = new
            {
                DeadLetteringOnMessageExpiration = true,
                DefaultMessageTimeToLive = "PT1H",
                LockDuration = "PT1M",
                MaxDeliveryCount,
                RequiresSession = false
            }
        };

        return JsonSerializer.Serialize(new
        {
            UserConfig = new
            {
                Namespaces = new[]
                {
                    new
                    {
                        Name = "sbemulatorns",
                        Topics = Enumerable.Range(1, TopicCount).Select(i => new
                        {
                            Name = $"topic-{i}",
                            Properties = new { DefaultMessageTimeToLive = "PT1H" },
                            Subscriptions = new[]
                            {
                                Subscription("email-notification"),
                                Subscription("audit-events")
                            }
                        })
                    }
                },
                Logging = new { Type = "Console" }
            }
        });
    }
}

[CollectionDefinition(Name)]
public sealed class ServiceBusCollection : ICollectionFixture<ServiceBusFixture>
{
    public const string Name = "ServiceBus";
}

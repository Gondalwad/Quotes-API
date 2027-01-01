using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Azure;
using Azure.Communication.Email;
using Azure.Core.Pipeline;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using Polly.Registry;
using QuotesApi.Emailer;
using EmailMessage = QuotesApi.Emailer.EmailMessage;

namespace Quotes.Tests.Unit;

public class EmailSenderTests
{
    private static readonly EmailMessage Message =
        new("user@example.com", "Hello", "<p>Hi there</p>", "Hi there");

    private static IOptions<EmailOptions> Options(int smtpPort = 1025) =>
        Microsoft.Extensions.Options.Options.Create(new EmailOptions
        {
            Provider = EmailProvider.Smtp,
            SenderAddress = "quotes@example.com",
            SmtpHost = "127.0.0.1",
            SmtpPort = smtpPort
        });

    [Fact]
    public async Task Acs_SendsBothVersions_FromTheConfiguredAddress()
    {
        var http = new StubHttp(HttpStatusCode.Accepted);

        await CreateAcsSender(http)
            .SendAsync(Message, CancellationToken.None);

        using var json = JsonDocument.Parse(http.Body!);
        var content = json.RootElement.GetProperty("content");
        Assert.Equal("quotes@example.com", json.RootElement.GetProperty("senderAddress").GetString());
        Assert.Equal("Hello", content.GetProperty("subject").GetString());
        Assert.Equal("<p>Hi there</p>", content.GetProperty("html").GetString());
        Assert.Equal("Hi there", content.GetProperty("plainText").GetString());
        Assert.Contains("user@example.com", json.RootElement.GetProperty("recipients").ToString());
    }

    [Fact]
    public async Task Acs_TriesAgain_WhenAzureIsTooBusy()
    {
        var http = new StubHttp(HttpStatusCode.TooManyRequests, HttpStatusCode.Accepted);

        await CreateAcsSender(http).SendAsync(Message, CancellationToken.None);

        Assert.Equal(2, http.Calls);
    }

    // After a 500 the email may have been sent, so a retry could send it twice.
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task Acs_Throws_WithoutRetrying_OnOtherErrors(HttpStatusCode status)
    {
        var http = new StubHttp(status);

        await Assert.ThrowsAsync<RequestFailedException>(
            () => CreateAcsSender(http).SendAsync(Message, CancellationToken.None));

        Assert.Equal(1, http.Calls);
    }

    [Fact]
    public async Task Acs_StopsCallingAzure_AfterRepeatedFailures()
    {
        var http = new StubHttp(HttpStatusCode.InternalServerError);
        var sender = CreateAcsSender(http);
        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAsync<RequestFailedException>(
                () => sender.SendAsync(Message, CancellationToken.None));

        await Assert.ThrowsAsync<BrokenCircuitException>(
            () => sender.SendAsync(Message, CancellationToken.None));

        Assert.Equal(3, http.Calls);
    }

    [Fact]
    public async Task Smtp_DeliversBothVersions()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var received = ReceiveOneEmailAsync(listener);

        await new SmtpEmailSender(Options(((IPEndPoint)listener.LocalEndpoint).Port))
            .SendAsync(Message, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));

        var email = await received.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("RCPT TO:<user@example.com>", email);
        Assert.Contains("Subject: Hello", email);
        Assert.Contains("text/plain", email);
        Assert.Contains("text/html", email);
    }

    [Theory]
    [InlineData("None", typeof(NullEmailSender))]
    [InlineData("Smtp", typeof(SmtpEmailSender))]
    [InlineData("Acs", typeof(AcsEmailSender))]
    public void TheProviderSetting_ChoosesTheSender(string provider, Type expected)
    {
        using var services = CreateServices(
            ("Provider", provider),
            ("SenderAddress", "quotes@example.com"),
            ("AcsEndpoint", "https://example.communication.azure.com"));

        Assert.IsType(expected, services.GetRequiredService<IEmailSender>());
    }

    [Theory]
    [InlineData("Provider=Acs;SenderAddress=quotes@example.com")]              // no endpoint
    [InlineData("Provider=Acs;SenderAddress=quotes@example.com;AcsEndpoint=http://example.com")]
    [InlineData("Provider=Acs;AcsEndpoint=https://example.com")]               // no sender
    [InlineData("Provider=Smtp;SenderAddress=quotes@example.com;SmtpPort=0")]
    [InlineData("AppUrl=javascript:alert(1)")]
    public void WrongSettings_AreRejected(string settings)
    {
        using var services = CreateServices(settings.Split(';')
            .Select(s => s.Split('=', 2)).Select(p => (p[0], p[1])).ToArray());

        Assert.Throws<OptionsValidationException>(
            () => services.GetRequiredService<IOptions<EmailOptions>>().Value);
    }

    [Fact]
    public void WithoutSettings_EmailIsOff()
    {
        using var services = CreateServices();

        Assert.IsType<NullEmailSender>(services.GetRequiredService<IEmailSender>());
    }

    private static ServiceProvider CreateServices(params (string Key, string Value)[] settings) =>
        new ServiceCollection()
            .AddLogging()
            .AddEmailer(new ConfigurationBuilder()
                .AddInMemoryCollection(settings.ToDictionary(
                    s => $"{EmailOptions.SectionName}:{s.Key}", s => (string?)s.Value))
                .Build())
            .BuildServiceProvider();

    // With the app's real pipeline.
    private static AcsEmailSender CreateAcsSender(HttpMessageHandler http) =>
        new(CreateAcsClient(http), Options(),
            CreateServices().GetRequiredService<ResiliencePipelineProvider<string>>()
                .GetPipeline(EmailerExtensions.AcsPipeline));

    private static EmailClient CreateAcsClient(HttpMessageHandler http)
    {
        var options = new EmailClientOptions { Transport = new HttpClientTransport(http) };
        options.Retry.MaxRetries = 0;
        return new EmailClient(
            new Uri("https://example.communication.azure.com"),
            new AzureKeyCredential(Convert.ToBase64String(new byte[32])), options);
    }

    // The smallest SMTP server that SmtpClient accepts. Returns all it was sent.
    private static async Task<string> ReceiveOneEmailAsync(TcpListener listener)
    {
        using var client = await listener.AcceptTcpClientAsync();
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
        await using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false))
        {
            NewLine = "\r\n",
            AutoFlush = true
        };
        var received = new StringBuilder();
        var inData = false;

        await writer.WriteLineAsync("220 test");
        while (await reader.ReadLineAsync() is { } line)
        {
            received.AppendLine(line);

            if (inData && line != ".") continue;
            if (line == "QUIT") break;

            inData = line == "DATA";
            await writer.WriteLineAsync(inData ? "354 go on" : "250 ok");
            if (line == ".") break;
        }

        return received.ToString();
    }

    private sealed class StubHttp(params HttpStatusCode[] statuses) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);

            // The last status repeats.
            var status = statuses[Math.Min(Calls++, statuses.Length - 1)];
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(
                    """{"id":"1","status":"Running"}""", Encoding.UTF8, "application/json")
            };
            response.Headers.Add("Operation-Location",
                "https://example.communication.azure.com/emails/operations/1?api-version=2023-03-31");
            return response;
        }
    }
}

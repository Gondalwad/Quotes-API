using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Quotes.Tests.Integration.Infrastructure;

namespace Quotes.Tests.Integration;

// POST /api/auth/register, through the real pipeline and a real
// SQL Server database (one per test).
[Collection(SqlServerCollection.Name)]
public class RegisterUserEndpointTests : IntegrationTestBase
{
    public RegisterUserEndpointTests(SqlServerContainerFixture sqlServer) : base(sqlServer) { }

    private const string Url = "/api/auth/register";
    private const string Email = "new.user@example.com";
    private const string Password = "P@ssw0rd!";

    private const string RequiredMessage = "Email and password are required.";
    private const string InvalidEmailMessage = "Invalid email format.";
    private const string ShortPasswordMessage = "Password must be at least 8 characters long.";
    private const string DuplicateMessage = "A user with this email already exists.";

    private Task<HttpResponseMessage> RegisterAsync(string? email, string? password) =>
        Client.PostAsJsonAsync(Url, new { email, password });

    private Task<int> UserCountAsync() =>
        WithDbAsync(db => db.Users.CountAsync());

    private static async Task AssertBadRequestAsync(
        HttpResponseMessage response, string expectedMessage)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(expectedMessage, await response.Content.ReadFromJsonAsync<string>());
    }

    // ---------- success ----------

    [Fact]
    public async Task Register_ValidRequest_Returns201WithIdAndEmailOnly()
    {
        var response = await RegisterAsync(Email, Password);
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        // There is no GET endpoint for users, so no Location header.
        Assert.Null(response.Headers.Location);

        // Exactly { id, email }: never the password or its hash.
        var properties = body.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "email", "id" }, properties);
        Assert.Equal(Email, body.GetProperty("email").GetString());

        var id = body.GetProperty("id").GetInt32();
        var stored = await WithDbAsync(db => db.Users.SingleAsync());
        Assert.Equal(id, stored.Id);
        Assert.Equal(Email, stored.Email);
    }

    [Fact]
    public async Task Register_StoresABCryptHash_NotThePlainPassword()
    {
        var response = await RegisterAsync(Email, Password);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var stored = await WithDbAsync(db => db.Users.SingleAsync());

        Assert.NotEqual(Password, stored.PasswordHash);
        Assert.StartsWith("$2", stored.PasswordHash);
        Assert.True(BCrypt.Net.BCrypt.Verify(Password, stored.PasswordHash));
    }

    [Fact]
    public async Task Register_ThenLogin_WithTheSameCredentials_ReturnsTokens()
    {
        var register = await RegisterAsync(Email, Password);
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);

        var login = await Client.PostAsJsonAsync(
            "/api/auth/login", new { email = Email, password = Password });
        var body = await ReadJsonAsync(login);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.False(string.IsNullOrEmpty(body.GetProperty("access_token").GetString()));
        Assert.False(string.IsNullOrEmpty(body.GetProperty("refresh_token").GetString()));
    }

    [Fact]
    public async Task Register_ThenLogin_WithAWrongPassword_Returns401()
    {
        await RegisterAsync(Email, Password);

        var login = await Client.PostAsJsonAsync(
            "/api/auth/login", new { email = Email, password = "Wrong-P@ssw0rd" });

        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }

    [Fact]
    public async Task Register_DoesNotRequireAuthentication_AndIssuesNoTokens()
    {
        // Client has no Authorization header.
        var response = await RegisterAsync(Email, Password);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(0, await WithDbAsync(db => db.RefreshTokens.CountAsync()));
    }

    // ---------- required fields ----------

    [Theory]
    [InlineData("", Password)]
    [InlineData("   ", Password)]
    [InlineData(null, Password)]
    [InlineData(Email, "")]
    [InlineData(Email, "        ")] // 8 spaces: long enough, but blank
    [InlineData(Email, null)]
    [InlineData(null, null)]
    public async Task Register_MissingOrBlankFields_Returns400(string? email, string? password)
    {
        var response = await RegisterAsync(email, password);

        await AssertBadRequestAsync(response, RequiredMessage);
        Assert.Equal(0, await UserCountAsync());
    }

    [Fact]
    public async Task Register_EmptyJsonObject_Returns400()
    {
        var response = await Client.PostAsync(
            Url, new StringContent("{}", Encoding.UTF8, "application/json"));

        await AssertBadRequestAsync(response, RequiredMessage);
        Assert.Equal(0, await UserCountAsync());
    }

    [Fact]
    public async Task Register_NoBody_Returns400()
    {
        var response = await Client.PostAsync(
            Url, new StringContent("", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await UserCountAsync());
    }

    // ---------- email format ----------

    [Theory]
    [InlineData("plainaddress")]
    [InlineData("no-at-sign.example.com")]
    [InlineData("user@")]
    [InlineData("@example.com")]
    [InlineData("user@example")]          // no dot in the domain
    [InlineData("user@@example.com")]
    [InlineData("first last@example.com")]
    [InlineData(" user@example.com")]      // surrounding whitespace is rejected
    [InlineData("user@example.com ")]
    public async Task Register_InvalidEmailFormat_Returns400(string email)
    {
        var response = await RegisterAsync(email, Password);

        await AssertBadRequestAsync(response, InvalidEmailMessage);
        Assert.Equal(0, await UserCountAsync());
    }

    [Fact]
    public async Task Register_EmailOf254Characters_IsAccepted()
    {
        const string domain = "@example.com";
        var email = new string('a', 254 - domain.Length) + domain;

        var response = await RegisterAsync(email, Password);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(email, (await WithDbAsync(db => db.Users.SingleAsync())).Email);
    }

    [Theory]
    [InlineData(255)]
    [InlineData(451)]  // longer than the nvarchar(450) column: must be 400, not 500
    [InlineData(5000)]
    public async Task Register_EmailLongerThan254Characters_Returns400(int length)
    {
        const string domain = "@example.com";
        var email = new string('a', length - domain.Length) + domain;

        var response = await RegisterAsync(email, Password);

        await AssertBadRequestAsync(response, InvalidEmailMessage);
        Assert.Equal(0, await UserCountAsync());
    }

    // ---------- password length ----------

    [Theory]
    [InlineData("a")]
    [InlineData("Sh0rt!")]
    [InlineData("Seven7!")] // 7 characters
    public async Task Register_PasswordShorterThan8Characters_Returns400(string password)
    {
        var response = await RegisterAsync(Email, password);

        await AssertBadRequestAsync(response, ShortPasswordMessage);
        Assert.Equal(0, await UserCountAsync());
    }

    [Fact]
    public async Task Register_PasswordOfExactly8Characters_IsAccepted()
    {
        var response = await RegisterAsync(Email, "Eight8!x");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // ---------- duplicates ----------

    [Fact]
    public async Task Register_ExistingEmail_Returns409_AndKeepsTheOriginalUser()
    {
        var existingId = await SeedUserAsync(Email, Password);

        var response = await RegisterAsync(Email, "An0ther-P@ssword");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(DuplicateMessage, await response.Content.ReadFromJsonAsync<string>());

        // The original account and its password are untouched.
        var stored = await WithDbAsync(db => db.Users.SingleAsync());
        Assert.Equal(existingId, stored.Id);
        Assert.True(BCrypt.Net.BCrypt.Verify(Password, stored.PasswordHash));
    }

    [Fact]
    public async Task Register_SameEmailTwice_SecondCallReturns409()
    {
        var first = await RegisterAsync(Email, Password);
        var second = await RegisterAsync(Email, Password);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(1, await UserCountAsync());
    }

    [Fact]
    public async Task Register_SameEmailWithDifferentCase_Returns409()
    {
        // Users.Email uses the database's default case-insensitive
        // collation, so these are the same address.
        await RegisterAsync(Email, Password);

        var response = await RegisterAsync(Email.ToUpperInvariant(), Password);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(1, await UserCountAsync());
    }

    [Fact]
    public async Task Register_ConcurrentRequestsForTheSameEmail_CreateOneUser_RestGet409()
    {
        // Several requests can pass the "already exists" check together;
        // the unique index then rejects all but one insert. Every loser
        // must get 409 (never 500), whichever check caught it.
        const int attempts = 8;

        var responses = await Task.WhenAll(
            Enumerable.Range(0, attempts).Select(_ => RegisterAsync(Email, Password)));

        var statuses = responses.Select(r => r.StatusCode).ToList();

        Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.Created));
        Assert.Equal(attempts - 1, statuses.Count(s => s == HttpStatusCode.Conflict));
        Assert.Equal(1, await UserCountAsync());
    }

    [Fact]
    public async Task Register_DifferentEmails_CreateSeparateUsers()
    {
        var first = await RegisterAsync("first@example.com", Password);
        var second = await RegisterAsync("second@example.com", Password);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);

        var firstId = (await ReadJsonAsync(first)).GetProperty("id").GetInt32();
        var secondId = (await ReadJsonAsync(second)).GetProperty("id").GetInt32();
        Assert.NotEqual(firstId, secondId);
        Assert.Equal(2, await UserCountAsync());
    }
}

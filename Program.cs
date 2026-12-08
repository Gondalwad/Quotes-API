
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Middleware;
using QuotesApi.Models;

var builder = WebApplication.CreateBuilder(args);

// Register services
builder.Services.AddInfrastructure(builder.Configuration);

var app = builder.Build();

// Register exception middleware
app.UseMiddleware<ExceptionMiddleware>();

// Apply database migrations at startup
await using (var scope = app.Services.CreateAsyncScope())
{
    var dbContext = scope.ServiceProvider
        .GetRequiredService<QuotesDbContext>();

    await dbContext.Database.MigrateAsync();

    if (app.Environment.IsDevelopment())
    {
        var user = await dbContext.Users.FirstOrDefaultAsync(
            u => u.Email == "test@example.com");

        if (user == null)
        {
            user = new User
            {
                Email = "test@example.com",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("1234")
            };

            dbContext.Users.Add(user);
        }
        else
        {
            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword("1234");
        }

        await dbContext.SaveChangesAsync();

        Console.WriteLine("Test user is ready.");
    }
}

app.UseAuthentication();
app.UseAuthorization();
// Map API endpoints
app.MapAuthEndpoints();
app.MapQuoteEndpoints();

app.MapCollectionEndpoints();

app.Run();

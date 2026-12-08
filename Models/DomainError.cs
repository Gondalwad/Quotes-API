namespace QuotesApi.Models;

// A simple validation error coming from the domain (not tied to HTTP).
public record DomainError(string Field, string Message);

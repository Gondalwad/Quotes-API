using QuotesApi.Models;

namespace QuotesApi.Services;

public enum RefreshTokenStatus
{
    Valid,
    NotFound,
    Reused,
    Revoked,
    Expired
}

public class RefreshTokenValidator
{
    private readonly IClock _clock;

    public RefreshTokenValidator(IClock clock)
    {
        _clock = clock;
    }

    public RefreshTokenStatus Validate(RefreshToken? token)
    {
        if (token == null)
            return RefreshTokenStatus.NotFound;

        if (token.ReplacedByToken != null)
            return RefreshTokenStatus.Reused;

        if (token.RevokedAt != null)
            return RefreshTokenStatus.Revoked;

        if (token.ExpiresAt <= _clock.UtcNow.UtcDateTime)
            return RefreshTokenStatus.Expired;

        return RefreshTokenStatus.Valid;
    }
}
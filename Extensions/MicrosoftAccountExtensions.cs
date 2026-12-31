using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Validators;

namespace QuotesApi.Extensions;

public static class MicrosoftAccountExtensions
{
    // "common" has the signing keys for every directory and for personal
    // accounts. The audience is still checked, so a token must be for this API.
    private const string AnyAccountAuthority =
        "https://login.microsoftonline.com/common/v2.0";

    /// <summary>
    /// Accepts users of every Microsoft directory and personal accounts,
    /// instead of one directory only.
    /// </summary>
    public static void AcceptAnyMicrosoftAccount(this JwtBearerOptions options)
    {
        options.Authority = AnyAccountAuthority;

        var validation = options.TokenValidationParameters;
        validation.ValidIssuer = null;
        validation.IssuerValidator = ValidateIssuer;

        // Some keys may sign only for one directory. This checks that too.
        validation.EnableAadSigningKeyIssuerValidation();
    }

    // Every directory has its own issuer, which contains the directory's ID.
    // It must match the token's "tid", exactly as Microsoft writes it, because
    // the issuer is part of who owns a quote or collection.
    private static string ValidateIssuer(
        string issuer, SecurityToken token, TokenValidationParameters parameters)
    {
        if (token is JsonWebToken jwt &&
            jwt.TryGetPayloadValue<string>("tid", out var tenantId) &&
            Guid.TryParseExact(tenantId, "D", out var id) &&
            issuer == $"https://login.microsoftonline.com/{id}/v2.0")
        {
            return issuer;
        }

        throw new SecurityTokenInvalidIssuerException(
            "The token was not issued by a Microsoft directory.")
        {
            InvalidIssuer = issuer
        };
    }
}

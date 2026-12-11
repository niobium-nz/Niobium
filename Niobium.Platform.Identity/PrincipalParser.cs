using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace Niobium.Platform.Identity
{
    public class PrincipalParser(IOptions<IdentityServiceOptions> options)
    {
        public async Task<ClaimsPrincipal> ParseIDPrincipalAsync(string bearerToken, string? audience, CancellationToken cancellationToken = default)
        {
            try
            {
                RSA rsa = RSA.Create();
                rsa.ImportFromPem(options.Value.IDTokenPublicKey);
                RsaSecurityKey key = new(rsa)
                {
                    KeyId = "0"
                };
                string issuer = options.Value.IDTokenIssuer;
                return await ValidateAndDecodeJWTAsync(bearerToken, key, issuer, audience, cancellationToken);
            }
            catch (Exception)
            {
                throw new ApplicationException(Niobium.InternalError.AuthenticationRequired);
            }
        }

        /// <summary>Validates the current Identity assertion contract for a single application.</summary>
        public async Task<ClaimsPrincipal> ParseIdentityAssertionAsync(string assertion, string audience, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!Guid.TryParseExact(audience, "D", out Guid app) || app == Guid.Empty
                    || audience != app.ToString("D") || String.IsNullOrWhiteSpace(options.Value.IDTokenIssuer))
                    throw new InvalidDataException("The Identity issuer and application audience must be explicitly configured.");

                using RSA rsa = RSA.Create();
                rsa.ImportFromPem(options.Value.IDTokenPublicKey);
                TokenValidationParameters parameters = new()
                {
                    IssuerSigningKey = new RsaSecurityKey(rsa.ExportParameters(includePrivateParameters: false)) { KeyId = "0" },
                    ValidateIssuerSigningKey = true,
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                    RequireSignedTokens = true,
                    RequireExpirationTime = true,
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromMinutes(1),
                    ValidateIssuer = true,
                    ValidIssuer = options.Value.IDTokenIssuer,
                    ValidateAudience = true,
                    RequireAudience = true,
                    ValidAudience = audience,
                    IgnoreTrailingSlashWhenValidatingAudience = false,
                    AudienceValidator = (audiences, _, _) =>
                        audiences != null && audiences.SequenceEqual([audience], StringComparer.Ordinal),
                };
                TokenValidationResult result = await new JsonWebTokenHandler().ValidateTokenAsync(assertion, parameters);
                cancellationToken.ThrowIfCancellationRequested();
                if (!result.IsValid)
                    throw new InvalidDataException("Invalid Identity assertion.");

                ClaimsPrincipal principal = new(result.ClaimsIdentity);
                Claim[] users = principal.FindAll(ClaimTypes.Sid).ToArray();
                Claim[] apps = principal.FindAll(ClaimTypes.GroupSid).ToArray();
                if (users.Length != 1 || !Guid.TryParse(users[0].Value, out Guid user) || user == Guid.Empty
                    || apps.Length != 1 || !Guid.TryParse(apps[0].Value, out Guid group) || group != app)
                    throw new InvalidDataException("Invalid Identity assertion subject or application.");

                return principal;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                throw new ApplicationException(Niobium.InternalError.AuthenticationRequired);
            }
        }

        public async Task<ClaimsPrincipal> ParseAsync(string bearerToken, CancellationToken cancellationToken = default)
        {
            try
            {
                SymmetricSecurityKey key = new(Encoding.UTF8.GetBytes(options.Value.AccessTokenSecret!))
                {
                    KeyId = "0"
                };
                string issuer = options.Value.AccessTokenIssuer;
                string audience = options.Value.AccessTokenAudience;
                if (String.IsNullOrWhiteSpace(audience))
                    throw new InvalidDataException("The access token audience must be configured.");
                return await ValidateAndDecodeJWTAsync(bearerToken, key, issuer, audience, cancellationToken);
            }
            catch (Exception)
            {
                throw new ApplicationException(Niobium.InternalError.AuthenticationRequired);
            }
        }

        private static async Task<ClaimsPrincipal> ValidateAndDecodeJWTAsync(string jwt, SecurityKey key, string issuer, string? audience, CancellationToken cancellationToken)
        {
            TokenValidationParameters validationParameters = new()
            {
                ClockSkew = TimeSpan.FromMinutes(5),
                IssuerSigningKey = key,
                ValidateIssuerSigningKey = true,
                ValidAlgorithms = key is SymmetricSecurityKey ? [SecurityAlgorithms.HmacSha256] : [SecurityAlgorithms.RsaSha256],
                IgnoreTrailingSlashWhenValidatingAudience = false,
                RequireSignedTokens = true,
                RequireExpirationTime = true,
                ValidateLifetime = true,
                ValidateIssuer = true,
                ValidIssuer = issuer
            };

            if (!string.IsNullOrWhiteSpace(audience))
            {
                validationParameters.ValidAudience = audience;
                validationParameters.RequireAudience = true;
                validationParameters.ValidateAudience = true;
            }
            else
            {
                validationParameters.RequireAudience = false;
                validationParameters.ValidateAudience = false;
            }

            try
            {
                TokenValidationResult validationResult = await new JsonWebTokenHandler().ValidateTokenAsync(jwt, validationParameters);
                return !validationResult.IsValid
                    ? throw new ApplicationException(Niobium.InternalError.AuthenticationRequired, innerException: validationResult.Exception)
                    : new ClaimsPrincipal(validationResult.ClaimsIdentity);
            }
            catch (SecurityTokenValidationException stvex)
            {
                throw new InvalidDataException($"Token failed validation: {stvex.Message}");
            }
            catch (ArgumentException argex)
            {
                throw new ArgumentException($"Token was invalid: {argex.Message}");
            }
        }
    }
}

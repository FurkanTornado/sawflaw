using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;

namespace SawFlaw.Api.Security;

public sealed class AccessTokenIssuer(SymmetricSecurityKey signingKey, string issuer, string audience, TimeSpan lifetime)
{
    public (string Token, DateTimeOffset ExpiresAt) Issue(Guid userId, string email, IReadOnlyList<string> roles)
    {
        var now = DateTimeOffset.UtcNow;
        var expires = now.Add(lifetime);
        var claims = new List<Claim>
        {
            new("sub", userId.ToString()),
            new("email", email),
            new("jti", Guid.NewGuid().ToString())
        };
        claims.AddRange(roles.Select(role => new Claim("role", role)));
        var credentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(issuer, audience, claims, now.UtcDateTime, expires.UtcDateTime, credentials);
        return (new JwtSecurityTokenHandler().WriteToken(jwt), expires);
    }
}

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace nShop.Inventory.IntegrationTests;

/// <summary>
/// A lightweight, self-contained OIDC issuer used by the real signed-JWT integration tests.
/// It serves OIDC discovery metadata and a JWKS document over HTTPS on an ephemeral port and
/// owns the private RSA signing key; only the public key is exposed through the JWKS endpoint.
/// </summary>
public sealed class TestOidcIssuer : IAsyncDisposable
{
    public const string Audience = "inventory-api";
    public const string DefaultSubject = "real-jwt-user";

    private const string SigningKeyId = "nshop-test-signing-key";

    private readonly RSA _signingKey = RSA.Create(2048);
    private readonly RSA _certificateKey = RSA.Create(2048);
    private readonly WebApplication _app;
    private readonly X509Certificate2 _certificate;
    private string _authority = null!;

    public TestOidcIssuer()
    {
        var certificateRequest = new CertificateRequest(
            "CN=localhost",
            _certificateKey,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        san.AddIpAddress(IPAddress.IPv6Loopback);
        certificateRequest.CertificateExtensions.Add(san.Build());

        _certificate = certificateRequest.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(2));

        var builder = WebApplication.CreateBuilder();
        if (builder.Configuration is ConfigurationManager configurationManager)
        {
            // The Inventory API's appsettings.json is copied into the test output directory and
            // would otherwise leak its Kestrel endpoint defaults into this issuer host.
            configurationManager.Sources.Clear();
        }

        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0, listenOptions =>
            {
                listenOptions.Protocols = HttpProtocols.Http1AndHttp2;
                listenOptions.UseHttps(_certificate);
            });
        });
        _app = builder.Build();

        _app.MapGet("/.well-known/openid-configuration", () => new
        {
            issuer = _authority,
            jwks_uri = $"{_authority}/jwks"
        });
        _app.MapGet("/jwks", () => new
        {
            keys = new[] { BuildJwk() }
        });
    }

    public string Authority => _authority;

    public async Task StartAsync()
    {
        await _app.StartAsync();
        var addresses = _app.Services
            .GetRequiredService<IServer>()
            .Features
            .Get<IServerAddressesFeature>()!
            .Addresses;
        _authority = addresses.First(address =>
            address.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A backchannel handler that trusts only this issuer's self-signed certificate, so the
    /// JwtBearer middleware can discover metadata and JWKS over HTTPS without weakening
    /// <c>RequireHttpsMetadata</c>.
    /// </summary>
    public HttpMessageHandler CreateBackchannelHandler() =>
        new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null &&
                string.Equals(
                    certificate.Thumbprint,
                    _certificate.Thumbprint,
                    StringComparison.OrdinalIgnoreCase)
        };

    public string CreateToken(
        Guid? tenantId,
        string? issuer = null,
        string? audience = null,
        RSA? signingKey = null,
        DateTime? expires = null,
        DateTime? notBefore = null,
        string? tenantClaim = null,
        string? subject = DefaultSubject,
        string? actorKind = "user")
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        if (subject is not null)
        {
            claims.Add(new Claim(JwtRegisteredClaimNames.Sub, subject));
        }

        if (actorKind is not null)
        {
            claims.Add(new Claim("actor_kind", actorKind));
        }

        if (tenantClaim is not null)
        {
            claims.Add(new Claim("tenant_id", tenantClaim));
        }
        else if (tenantId.HasValue)
        {
            claims.Add(new Claim("tenant_id", tenantId.Value.ToString()));
        }

        var signingCredentials = new SigningCredentials(
            new RsaSecurityKey(signingKey ?? _signingKey) { KeyId = SigningKeyId },
            SecurityAlgorithms.RsaSha256);

        var token = new JwtSecurityToken(
            issuer: issuer ?? Authority,
            audience: audience ?? Audience,
            claims: claims,
            notBefore: notBefore ?? DateTime.UtcNow.AddMinutes(-1),
            expires: expires ?? DateTime.UtcNow.AddMinutes(10),
            signingCredentials: signingCredentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private object BuildJwk()
    {
        var parameters = _signingKey.ExportParameters(false);
        return new
        {
            kty = "RSA",
            use = "sig",
            kid = SigningKeyId,
            alg = "RS256",
            n = Base64UrlEncoder.Encode(parameters.Modulus),
            e = Base64UrlEncoder.Encode(parameters.Exponent)
        };
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _signingKey.Dispose();
        _certificateKey.Dispose();
        _certificate.Dispose();
    }
}


using System.Text;
using Bizcord.ApiGateway.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Ocelot.DependencyInjection;

namespace Bizcord.ApiGateway.Extensions;

public static class ServiceExtensions
{
    public static IServiceCollection AddJwtTokenService(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton(
            new JwtTokenService(GetSigningKey(configuration)));

        return services;
    }

    public static IServiceCollection AddApiGatewayServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var signingKey = GetSigningKey(configuration);

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(
                JwtBearerDefaults.AuthenticationScheme,
                options =>
                {
                    // Preserve the original JWT claim names.
                    options.MapInboundClaims = false;

                    options.TokenValidationParameters =
                        new TokenValidationParameters
                        {
                            ValidateIssuer = true,
                            ValidIssuer = JwtTokenService.Issuer,

                            ValidateAudience = true,
                            ValidAudience = JwtTokenService.Audience,

                            ValidateLifetime = true,

                            ValidateIssuerSigningKey = true,
                            IssuerSigningKey = new SymmetricSecurityKey(
                                Encoding.UTF8.GetBytes(signingKey)),

                            ValidAlgorithms = new[]
                            {
                                SecurityAlgorithms.HmacSha256
                            },

                            NameClaimType = "sub",
                            RoleClaimType = "role",

                            ClockSkew = TimeSpan.Zero
                        };
                });

        services.AddAuthorization();
        services.AddOcelot(configuration);

        return services;
    }

    private static string GetSigningKey(
        IConfiguration configuration)
    {
        var key = configuration["AuthenticationProviderKey"];

        if (string.IsNullOrWhiteSpace(key) ||
            Encoding.UTF8.GetByteCount(key) < 32)
        {
            throw new InvalidOperationException(
                "A JWT signing key of at least 32 bytes is required.");
        }

        return key;
    }
}

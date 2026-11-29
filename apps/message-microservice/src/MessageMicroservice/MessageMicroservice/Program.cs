
using System.Text;
using System.Text.Json;
using EasyNetQ;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using MessageMicroservice.Application.Interfaces;
using MessageMicroservice.Application.Services;
using MessageMicroservice.Domain.Repositories;
using MessageMicroservice.Infrastructure.Repositories;
using MessageMicroservice.Messaging;
using MessageMicroservice.Sagas;
using MessageMicroservice.Sagas.Services;
using MessageMicroservice.GraphQL;

var builder = WebApplication.CreateBuilder(args);

// REST API configuration
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// GraphQL configuration
builder.Services
    .AddGraphQLServer()
    .AddQueryType<MessageQuery>();

// Vault configuration
string? vaultAddress = builder.Configuration["VAULT_ADDR"];
string? vaultToken = builder.Configuration["VAULT_TOKEN"];

string rabbitMqConnectionString;
bool vaultConfigured = false;

// Load RabbitMQ credentials from Vault when configured.
if (!string.IsNullOrWhiteSpace(vaultAddress) ||
    !string.IsNullOrWhiteSpace(vaultToken))
{
    if (string.IsNullOrWhiteSpace(vaultAddress) ||
        string.IsNullOrWhiteSpace(vaultToken))
    {
        throw new InvalidOperationException(
            "Both VAULT_ADDR and VAULT_TOKEN must be configured.");
    }

    using var httpClient = new HttpClient
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    httpClient.DefaultRequestHeaders.Add(
        "X-Vault-Token",
        vaultToken);

    string secretUrl =
        $"{vaultAddress.TrimEnd('/')}/v1/secret/data/message-service";

    using var response = await httpClient.GetAsync(secretUrl);

    if (!response.IsSuccessStatusCode)
    {
        throw new InvalidOperationException(
            $"Vault secret request failed. HTTP {(int)response.StatusCode}.");
    }

    string json = await response.Content.ReadAsStringAsync();

    using var document = JsonDocument.Parse(json);

    rabbitMqConnectionString = document.RootElement
        .GetProperty("data")
        .GetProperty("data")
        .GetProperty("RabbitMqConnectionString")
        .GetString()
        ?? throw new InvalidOperationException(
            "RabbitMQ connection string is missing from Vault.");

    if (string.IsNullOrWhiteSpace(rabbitMqConnectionString))
    {
        throw new InvalidOperationException(
            "RabbitMQ connection string is empty.");
    }

    vaultConfigured = true;
}
else
{
    // Local development and automated test configuration.
    rabbitMqConnectionString =
        $"host={builder.Configuration["RabbitMQ:Host"] ?? "localhost"}";
}

// JWT authentication configuration
string? jwtSigningKey =
    builder.Configuration["AuthenticationProviderKey"];

// Require a signing key when running the integrated environment.
if (vaultConfigured &&
    string.IsNullOrWhiteSpace(jwtSigningKey))
{
    throw new InvalidOperationException(
        "JWT signing key must be configured.");
}

if (!string.IsNullOrWhiteSpace(jwtSigningKey) &&
    Encoding.UTF8.GetByteCount(jwtSigningKey) < 32)
{
    throw new InvalidOperationException(
        "JWT signing key must contain at least 32 bytes.");
}

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        // Preserve original JWT claim names.
        options.MapInboundClaims = false;

        options.TokenValidationParameters =
            new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = "bizcord-identity",

                ValidateAudience = true,
                ValidAudience = "internal-api",

                ValidateLifetime = true,
                RequireExpirationTime = true,

                RequireSignedTokens = true,
                ValidateIssuerSigningKey = true,

                IssuerSigningKey =
                    string.IsNullOrWhiteSpace(jwtSigningKey)
                        ? null
                        : new SymmetricSecurityKey(
                            Encoding.UTF8.GetBytes(jwtSigningKey)),

                ValidAlgorithms = new[]
                {
                    SecurityAlgorithms.HmacSha256
                },

                NameClaimType = "sub",
                RoleClaimType = "role",

                ClockSkew = TimeSpan.Zero
            };
    });

// Role-based authorization for internal endpoints.
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("InternalServiceOnly", policy =>
    {
        policy.RequireAuthenticatedUser();
        policy.RequireRole("internal-service");
    });
});

// RabbitMQ configuration
builder.Services.AddSingleton<IBus>(
    RabbitHutch.CreateBus(rabbitMqConnectionString)
);

builder.Services.AddSingleton<
    IMessageClient,
    EasyNetQMessageClient>();

builder.Services.AddHostedService<MessageSubscriber>();

// Message repository and application service
builder.Services.AddSingleton<
    IMessageRepository,
    MessageRepository>();

builder.Services.AddScoped<
    IMessageService,
    MessageService>();

// Saga state repository
string sagaStoragePath = System.IO.Path.Combine(
    Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData),
    "Bizcord",
    "W46SagaState"
);

builder.Services.AddSingleton<
    IFileUploadSagaStateRepository>(
    _ => new JsonFileUploadSagaStateRepository(
        sagaStoragePath
    )
);

// Saga orchestrator
builder.Services.AddSingleton<
    FileUploadSagaOrchestrator>();

// Saga business handlers
builder.Services.AddSingleton<
    FileStorageSagaHandler>();

builder.Services.AddSingleton<
    StorageQuotaSagaHandler>();

builder.Services.AddSingleton<
    AttachmentMessageSagaHandler>();

builder.Services.AddSingleton<
    ChannelSagaHandler>();

// Saga RabbitMQ subscriber
builder.Services.AddHostedService<
    FileUploadSagaSubscriber>();

// Application startup
var app = builder.Build();

// Log the configuration source without exposing secrets.
if (vaultConfigured)
{
    app.Logger.LogInformation(
        "RabbitMQ connection string loaded from Vault successfully.");
}
else
{
    app.Logger.LogWarning(
        "Vault is not configured. Using local RabbitMQ configuration.");
}

if (!string.IsNullOrWhiteSpace(jwtSigningKey))
{
    app.Logger.LogInformation(
        "JWT authentication configured successfully.");
}
else
{
    app.Logger.LogWarning(
        "JWT signing key is missing. Protected endpoints cannot authenticate tokens.");
}

// Enable Swagger in Development.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

// Authentication must execute before authorization.
app.UseAuthentication();
app.UseAuthorization();

// REST API endpoints
app.MapControllers();

// GraphQL endpoint
app.MapGraphQL();

app.Run();

// Keep Program accessible to integration tests.
public partial class Program { }

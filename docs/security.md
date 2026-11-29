
# Security — Message Microservice

## 1. Overview

The Bizcord Message Microservice implements two complementary security mechanisms:

- East/West security using JWT authentication and role-based authorization.
- Centralized secrets management using HashiCorp Vault.

The implementation protects internal service operations and separates sensitive configuration from application source code.

Security responsibilities are distributed between the API Gateway, the receiving microservice, and the secrets management infrastructure.

The design follows the principles of defense in depth, least privilege, and separation of concerns.

## 2. East/West Security

### 2.1 Protected Endpoints

The internal message publishing operation is restricted to authenticated callers with the internal-service role.

| Component | Method | Endpoint |
|---|---|---|
| API Gateway | POST | /internal/messages/publish |
| Message Microservice | POST | /api/messages/publish |

Required JWT role:

`internal-service`

The API Gateway and Message Microservice independently validate incoming requests to the protected operation.

### 2.2 Authentication

Both applications implement JWT Bearer authentication.

| Configuration | Value |
|---|---|
| Token issuer | bizcord-identity |
| Token audience | internal-api |
| Signing algorithm | HMAC SHA-256 |
| Identity claim | sub |
| Role claim | role |
| Clock skew | Zero |
| Signature validation | Enabled |
| Issuer validation | Enabled |
| Audience validation | Enabled |
| Lifetime validation | Enabled |

Both applications receive the same JWT signing key through runtime configuration.

The Docker Compose configuration maps the JWT_SIGNING_KEY environment variable to AuthenticationProviderKey.

The signing key must contain at least 32 bytes.

The signing key is not stored in application source code.

### 2.3 Authorization

The API Gateway uses Ocelot RouteClaimsRequirement to restrict the internal publishing route.

```json
{
  "RouteClaimsRequirement": {
    "role": "internal-service"
  }
}
```

The Message Microservice defines an authorization policy named InternalServiceOnly.

```csharp
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("InternalServiceOnly", policy =>
    {
        policy.RequireAuthenticatedUser();
        policy.RequireRole("internal-service");
    });
});
```

The internal publishing endpoint is protected using:

```csharp
[Authorize(Policy = "InternalServiceOnly")]
```

The receiving service independently validates the incoming JWT and required role.

Consequently, bypassing the API Gateway does not bypass authorization for the protected internal operation.

### 2.4 Scope-Based Gateway Authorization

The API Gateway also applies scope-based authorization to the configured message routes.

| Method | Endpoint | Required Scope |
|---|---|---|
| GET | /messages | message.read |
| POST | /messages | message.write |

Scopes represent permissions to perform specific operations.

Roles represent authorization categories associated with an authenticated identity.

The internal publishing route uses role-based authorization, while the standard message routes use scope-based authorization.

### 2.5 Identity Propagation

The API Gateway removes incoming client-supplied identity headers before executing the Ocelot proxy pipeline.

Ocelot populates the identity headers using validated JWT claims.

| Request Header | JWT Claim |
|---|---|
| X-UserId | sub |
| X-Role | role |

The receiving service does not rely on these headers alone to authorize protected internal operations.

Independent JWT validation remains responsible for enforcing the internal-service authorization policy.

### 2.6 Security Architecture

```mermaid
flowchart TD
    A[External Client] --> B[API Gateway]
    B --> C[JWT Authentication]
    C --> D[Scope or Role Authorization]
    D --> E[Message Microservice]
    F[Internal Service] --> E
    E --> G[Independent JWT Validation]
    G --> H[InternalServiceOnly Policy]
    H --> I[Protected Internal Operation]
```

The diagram illustrates the authorization path for the protected internal publishing operation.

The API Gateway also provides separate scope-based routes for ordinary message retrieval and creation.

### 2.7 Design Decisions

JWT was selected because signed tokens support identity and authorization claims that can be independently validated by receiving services.

Role-based authorization separates ordinary application users from internal service callers.

Scope-based authorization distinguishes between message retrieval and message creation permissions at the gateway.

Authorization at both the gateway and receiving service provides defense in depth.

The current implementation uses a shared symmetric signing key to simplify local service integration.

A production implementation would benefit from a dedicated identity provider and asymmetric token signing.

### 2.8 Observed Security Test Results

Internal endpoint protection was verified on 28 November 2026 and successfully repeated on 29 November 2026.

| Test | Gateway | Direct Microservice |
|---|---|---|
| Missing token | HTTP 401 — PASS | HTTP 401 — PASS |
| Invalid token | HTTP 401 — PASS | HTTP 401 — PASS |
| Member role | HTTP 403 — PASS | HTTP 403 — PASS |
| Internal-service role | HTTP 200 — PASS | HTTP 200 — PASS |

All eight internal endpoint security tests passed.

The Gateway routing and scope authorization tests were also successfully verified on 29 November 2026.

| Test | Observed Status |
|---|---|
| GET without token | HTTP 401 |
| GET with invalid token | HTTP 401 |
| GET with read scope | HTTP 200 |
| GET with write scope | HTTP 403 |
| POST with read scope | HTTP 403 |
| POST with write scope | HTTP 201 |

All six routing and scope authorization tests passed.

The combined Gateway smoke test suite completed with 14 successful scenarios and no failed scenarios.

## 3. HashiCorp Vault Integration

### 3.1 Secret Configuration

HashiCorp Vault stores the RabbitMQ connection string used by the Message Microservice.

| Configuration | Value |
|---|---|
| Vault version | 1.21.0 |
| Secrets engine | KV v2 |
| Engine path | secret |
| Secret path | message-service |
| Secret key | RabbitMqConnectionString |
| Application policy | message-service-read |
| Storage backend | File |
| Seal type | Shamir |
| Key shares | 3 |
| Unseal threshold | 2 |
| Application token TTL requested | 1 hour |

The application retrieves the RabbitMQ connection string during startup through the Vault HTTP API.

Internal Vault endpoint:

`http://vault:8200/v1/secret/data/message-service`

The application extracts the RabbitMqConnectionString property from the nested data.data object returned by the KV v2 API.

The retrieved connection string is used to configure the EasyNetQ RabbitMQ client.

The application logs the configuration source without printing the secret value.

### 3.2 Access Control Policy

The Message Microservice uses a restricted application token associated with the following policy:

```hcl
path "secret/data/message-service" {
  capabilities = ["read"]
}
```

The policy grants read access to the application's own secret.

It does not grant permission to:

- Modify the application secret.
- Delete the application secret.
- Read unrelated secrets.
- Manage Vault policies.
- Perform Vault administration.

The application token is created without the default policy.

This design follows the principle of least privilege.

The Vault administrator token is used for administration and application token creation.

It must not be supplied to the Message Microservice.

### 3.3 Vault Startup Behaviour

The Message Microservice reads the following configuration values:

- VAULT_ADDR
- VAULT_TOKEN

When either value is configured, both values must be present.

If one value is missing, application startup fails.

The application performs an HTTP request to retrieve the RabbitMQ secret using a ten-second HTTP client timeout.

Application startup fails if:

- Vault rejects the token.
- Vault is unavailable.
- Vault is sealed.
- The secret cannot be retrieved.
- The required connection string is missing or empty.

When Vault is configured, a JWT signing key must also be configured.

This fail-fast behaviour prevents the integrated application from starting with incomplete security configuration.

When neither Vault configuration value is present, a local RabbitMQ configuration fallback is retained for local development and automated testing.

### 3.4 Network Configuration

Vault runs in a dedicated Docker Compose configuration.

The Vault container is connected to the following Docker network:

`bizcord-vault-network`

The Message Microservice joins this network to access Vault through the internal Docker hostname vault.

The host-facing Vault port is restricted to the loopback interface.

```yaml
ports:
  - "127.0.0.1:8200:8200"
```

Vault administration is therefore available locally at:

`http://127.0.0.1:8200`

The Message Microservice uses the internal container network rather than the host-facing address.

### 3.5 Data Persistence

Vault uses file-based storage backed by a named Docker volume.

```hcl
storage "file" {
  path = "/vault/file"
}
```

The Docker Compose configuration mounts the vault-data volume at /vault/file.

This preserves Vault data across normal container restarts and container replacement.

Vault must be unsealed after a restart before stored secrets can be accessed.

Deleting the Docker volume removes the stored Vault data.

The file storage backend supports the current single-instance local configuration but does not provide a highly available Vault cluster.

### 3.6 Secrets Management Architecture

```mermaid
sequenceDiagram
    participant Admin as Vault Administrator
    participant Vault as HashiCorp Vault
    participant Service as Message Microservice
    participant RabbitMQ

    Admin->>Vault: Configure secret and read-only policy
    Admin->>Vault: Create restricted application token
    Admin-->>Service: Provide runtime configuration
    Service->>Vault: Request application secret
    Vault->>Vault: Validate token and policy

    alt Authorized request
        Vault-->>Service: Return RabbitMQ connection string
        Service->>RabbitMQ: Configure message client
    else Unauthorized or unavailable
        Vault-->>Service: Reject request
        Service->>Service: Fail application startup
    end
```

## 4. Running the Solution

All commands in this section are executed from the repository root using PowerShell.

Use a trusted local environment.

### 4.1 Start Vault

```powershell
docker compose -f .\vault\compose.yaml up -d
```

Starting Vault creates the shared Docker network required by the Message Microservice.

Check the Vault status:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault status
```

The Vault UI is available at:

http://localhost:8200/ui/

### 4.2 Initialize Vault for a New Installation

Initialize Vault only if the status indicates that it has not already been initialized.

The initial configuration uses:

- Three Shamir key shares.
- An unseal threshold of two.

Initialization can be performed through the Vault UI.

Alternatively, execute the following command for a new, uninitialized installation:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault operator init -key-shares=3 -key-threshold=2
```

Securely store the generated unseal keys and initial root token outside the repository.

Initialization output contains sensitive security information and must not be included in application logs, screenshots, or version control.

Do not initialize an existing Vault installation again.

### 4.3 Unseal Vault

An initialized Vault installation must be unsealed before secrets can be accessed.

The configured unseal threshold requires two distinct valid key shares.

Unseal Vault through the UI or execute:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault operator unseal
```

Enter the first unseal key when prompted.

Repeat the command and enter a second distinct key share:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault operator unseal
```

Verify the resulting status:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault status
```

Expected configuration:

```text
Initialized       true
Sealed            false
Total Shares      3
Threshold         2
Storage Type      file
```

Unseal keys must not be supplied as literal command-line arguments.

### 4.4 Authenticate for Vault Administration

Log in using an administrator token authorized to configure secrets and create application tokens.

```powershell
docker compose -f .\vault\compose.yaml exec vault vault login -method=token -no-print
```

Enter the administrator token when prompted.

The no-print option prevents the token from being displayed in the login result.

### 4.5 Configure the Secrets Engine

The following configuration operations are required for a new installation.

Inspect the enabled secrets engines:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault secrets list
```

Enable KV v2 at the secret path only if the required secrets engine is not already configured:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault secrets enable -path=secret kv-v2
```

Create the local development RabbitMQ secret:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault kv put secret/message-service "RabbitMqConnectionString=host=rabbitmq;port=5672;username=guest;password=guest"
```

The guest credentials correspond to the local RabbitMQ development configuration.

Production broker credentials must be configured separately using secure credential management.

For an existing Vault installation, do not recreate or overwrite a working secret unnecessarily.

### 4.6 Configure the Application Policy

Create the read-only access policy:

```powershell
@'
path "secret/data/message-service" {
  capabilities = ["read"]
}
'@ | docker compose -f .\vault\compose.yaml exec -T vault vault policy write message-service-read -
```

Verify the policy:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault policy read message-service-read
```

Expected policy:

```hcl
path "secret/data/message-service" {
  capabilities = ["read"]
}
```

### 4.7 Create a Restricted Application Token

Create an application token with the required read-only policy and a requested lifetime of one hour.

```powershell
$newVaultToken = docker compose -f .\vault\compose.yaml exec -T vault vault token create -policy=message-service-read -no-default-policy -ttl=1h -field=token

if ($LASTEXITCODE -ne 0 -or
    [string]::IsNullOrWhiteSpace($newVaultToken)) {
    throw "Vault token creation failed."
}

$env:VAULT_TOKEN = ($newVaultToken -join "").Trim()

Write-Host "Vault application token configured."
```

The token is captured directly into a PowerShell environment variable without displaying its value.

The application token must remain valid when the Message Microservice starts or retrieves its secret.

If the token expires, create a new restricted token and recreate the application container when necessary.

```powershell
docker compose -f .\apps\message-microservice\docker-compose.yml up -d --force-recreate message-service
```

The application does not currently perform automatic token renewal.

### 4.8 Configure the JWT Signing Key

Generate a signing key if one is not already available in the current PowerShell session.

```powershell
if ([string]::IsNullOrWhiteSpace($env:JWT_SIGNING_KEY)) {
    $keyBytes = New-Object byte[] 32

    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()

    try {
        $rng.GetBytes($keyBytes)

        $env:JWT_SIGNING_KEY = [Convert]::ToBase64String($keyBytes)
    }
    finally {
        $rng.Dispose()
    }
}

Write-Host "JWT signing key configured."
```

The API Gateway and Message Microservice must use the same signing key.

Changing the key requires both applications to be recreated with the updated configuration.

The signing key must not be committed to the repository.

### 4.9 Start the Applications

Execute both commands in the same PowerShell session containing the required environment variables.

```powershell
docker compose -f .\apps\message-microservice\docker-compose.yml up -d --build
```

```powershell
docker compose -f .\apps\api-gateway\docker-compose.yml up -d --build
```

When updating runtime credentials or the signing key, recreate the affected containers:

```powershell
docker compose -f .\apps\message-microservice\docker-compose.yml up -d --build --force-recreate

docker compose -f .\apps\api-gateway\docker-compose.yml up -d --build --force-recreate
```

### 4.10 Verify Application Startup

Inspect the Message Microservice logs:

```powershell
docker compose -f .\apps\message-microservice\docker-compose.yml logs --tail=60 message-service
```

Expected startup messages include:

```text
RabbitMQ connection string loaded from Vault successfully.
JWT authentication configured successfully.
File upload Saga subscriptions registered successfully.
Application started.
```

These messages confirm that the application loaded its Vault configuration, configured JWT authentication, registered Saga subscriptions, and completed startup.

They do not expose the RabbitMQ connection string or JWT signing key.

## 5. Security Verification

### 5.1 Automated Gateway and Internal Endpoint Verification

The existing smoke test script verifies Gateway routing, scope authorization, and internal endpoint protection.

Prerequisites:

- The API Gateway is running on port 8081.
- The Message Microservice is running on port 8080.
- Both applications use the same JWT signing key.
- Python 3 is installed.

Execute:

```powershell
python .\apps\api-gateway\tests\smoke.py
```

Expected successful output:

```text
=== Gateway Routing and Authorization ===
PASS: GET without token - HTTP 401
PASS: GET with invalid token - HTTP 401
PASS: GET with read scope - HTTP 200
PASS: GET with write scope - HTTP 403
PASS: POST with read scope - HTTP 403
PASS: POST with write scope - HTTP 201

=== East/West Security ===
PASS: Gateway without token - HTTP 401
PASS: Gateway with invalid token - HTTP 401
PASS: Gateway with member role - HTTP 403
PASS: Gateway with internal-service role - HTTP 200
PASS: Direct microservice without token - HTTP 401
PASS: Direct microservice with invalid token - HTTP 401
PASS: Direct microservice with member role - HTTP 403
PASS: Direct microservice with internal-service role - HTTP 200

=== Test Summary ===
Passed: 14/14
Failed: 0/14
```

The smoke test script returns a non-zero exit code if any verification scenario fails.

These results were observed during the integrated system verification on 29 November 2026.

### 5.2 Generate Development Test Tokens

The API Gateway provides a development Token Faucet for generating test identities.

The following PowerShell procedure generates tokens for a regular member and an internal service.

```powershell
$baseUrl = "http://localhost:8081"

$memberBody = @{
    claims = @{
        sub = "test-user"
        role = "member"
        scope = "message.write"
    }
} | ConvertTo-Json -Depth 5

$memberToken = (Invoke-RestMethod `
    -Uri "$baseUrl/faucet" `
    -Method Post `
    -ContentType "application/json" `
    -Body $memberBody `
    -ErrorAction Stop).value

$internalBody = @{
    claims = @{
        sub = "channel-service"
        role = "internal-service"
    }
} | ConvertTo-Json -Depth 5

$internalToken = (Invoke-RestMethod `
    -Uri "$baseUrl/faucet" `
    -Method Post `
    -ContentType "application/json" `
    -Body $internalBody `
    -ErrorAction Stop).value

if ([string]::IsNullOrWhiteSpace($memberToken) -or
    [string]::IsNullOrWhiteSpace($internalToken)) {
    throw "Test token generation failed."
}

Write-Host "Development test tokens generated."
```

The tokens are retained in PowerShell variables rather than printed.

The Token Faucet is intended for controlled local development and verification.

It is not a production authentication provider.

### 5.3 Verify Internal Endpoint Protection

The following script verifies authentication and authorization at both the API Gateway and the protected internal endpoint of the Message Microservice.

Run it in the same PowerShell session after generating the test tokens.

```powershell
$publishBody = @{
    sender = "channel-service"
    text = "East West Security Test"
} | ConvertTo-Json -Compress

function Test-InternalEndpoint {
    param (
        [string]$Name,
        [string]$Url,
        [string]$Token,
        [int]$ExpectedStatus
    )

    $headers = @{}

    if (-not [string]::IsNullOrWhiteSpace($Token)) {
        $headers["Authorization"] = "Bearer $Token"
    }

    try {
        $response = Invoke-WebRequest `
            -UseBasicParsing `
            -Uri $Url `
            -Method Post `
            -Headers $headers `
            -ContentType "application/json" `
            -Body $publishBody `
            -TimeoutSec 30 `
            -ErrorAction Stop

        $status = [int]$response.StatusCode
    }
    catch {
        if ($null -eq $_.Exception.Response) {
            throw "$Name failed: Connection error."
        }

        $status = [int]$_.Exception.Response.StatusCode
    }

    if ($status -ne $ExpectedStatus) {
        throw "$Name failed: Expected HTTP $ExpectedStatus, received HTTP $status."
    }

    Write-Host "PASS: $Name - HTTP $status" -ForegroundColor Green
}

$gatewayUrl = "http://localhost:8081/internal/messages/publish"

$directUrl = "http://localhost:8080/api/messages/publish"

foreach ($url in @($gatewayUrl, $directUrl)) {

    Write-Host "`nTesting $url"

    Test-InternalEndpoint `
        -Name "Missing token" `
        -Url $url `
        -ExpectedStatus 401

    Test-InternalEndpoint `
        -Name "Invalid token" `
        -Url $url `
        -Token "invalid-test-token" `
        -ExpectedStatus 401

    Test-InternalEndpoint `
        -Name "Member role" `
        -Url $url `
        -Token $memberToken `
        -ExpectedStatus 403

    Test-InternalEndpoint `
        -Name "Internal-service role" `
        -Url $url `
        -Token $internalToken `
        -ExpectedStatus 200
}

Write-Host "`nPASS: All eight internal endpoint security scenarios." -ForegroundColor Green
```

Expected behaviour:

- Missing credentials are rejected with HTTP 401.
- Invalid credentials are rejected with HTTP 401.
- Valid credentials without the required role are rejected with HTTP 403.
- Valid credentials with the internal-service role receive HTTP 200.

Direct access to the protected internal endpoint must enforce the same role requirement as access through the gateway.

## 6. Vault Verification

### 6.1 Expected Security Behaviour

| Verification Scenario | Expected Result |
|---|---|
| Read the authorized application secret | HTTP 200 |
| Read using an invalid application token | HTTP 403 |
| Read an unauthorized secret path | HTTP 403 |
| Write using the read-only application token | HTTP 403 |
| Read while Vault is sealed | HTTP 503 |
| Read after restart and unseal | HTTP 200 |

The access-control tests require an initialized and unsealed Vault instance and a valid restricted application token.

### 6.2 Repeatable Access Control Verification

Run the following PowerShell script in the session containing the valid application token.

The script verifies HTTP response status codes without displaying secret values.

```powershell
$vaultUrl = "http://127.0.0.1:8200/v1"

if ([string]::IsNullOrWhiteSpace($env:VAULT_TOKEN)) {
    throw "Vault application token is missing."
}

function Test-VaultAccess {
    param (
        [string]$Name,
        [string]$Path,
        [string]$Token,
        [int]$ExpectedStatus,
        [string]$Method = "GET",
        [string]$Body = ""
    )

    $parameters = @{
        Uri = "$vaultUrl/$Path"
        Method = $Method
        Headers = @{
            "X-Vault-Token" = $Token
        }
        UseBasicParsing = $true
        TimeoutSec = 15
        ErrorAction = "Stop"
    }

    if ($Method -eq "POST") {
        $parameters["ContentType"] = "application/json"
        $parameters["Body"] = $Body
    }

    try {
        $response = Invoke-WebRequest @parameters

        $status = [int]$response.StatusCode
    }
    catch {
        if ($null -eq $_.Exception.Response) {
            throw "$Name failed: Connection error."
        }

        $status = [int]$_.Exception.Response.StatusCode
    }

    if ($status -ne $ExpectedStatus) {
        throw "$Name failed: Expected HTTP $ExpectedStatus, received HTTP $status."
    }

    Write-Host "PASS: $Name - HTTP $status" -ForegroundColor Green
}

Test-VaultAccess `
    -Name "Read own secret" `
    -Path "secret/data/message-service" `
    -Token $env:VAULT_TOKEN `
    -ExpectedStatus 200

Test-VaultAccess `
    -Name "Invalid token" `
    -Path "secret/data/message-service" `
    -Token "hvs.invalid-test-token" `
    -ExpectedStatus 403

Test-VaultAccess `
    -Name "Unauthorized path" `
    -Path "secret/data/other-service" `
    -Token $env:VAULT_TOKEN `
    -ExpectedStatus 403

Test-VaultAccess `
    -Name "Unauthorized write" `
    -Path "secret/data/message-service" `
    -Token $env:VAULT_TOKEN `
    -Method "POST" `
    -Body '{"options":{"cas":0},"data":{"PermissionTest":"must-not-write"}}' `
    -ExpectedStatus 403

Write-Host "`nPASS: All four Vault access-control scenarios." -ForegroundColor Green
```

The invalid token is intentionally non-functional.

The unauthorized write test uses KV v2 check-and-set with cas set to zero.

For an existing secret, this prevents the verification request from overwriting that secret if the access-control configuration is unexpectedly permissive.

The expected result remains HTTP 403, confirming that the read-only application token does not have write permission.

Execute this test only when the application secret already exists.

### 6.3 Verify Vault Persistence

Perform this procedure in an isolated local environment.

Restarting Vault temporarily prevents access to stored secrets.

Before restarting, inspect the current secret metadata using an administrator token:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault login -method=token -no-print
```

```powershell
docker compose -f .\vault\compose.yaml exec vault vault kv metadata get secret/message-service
```

Record the secret's current version and creation timestamp.

Inspect the application policy:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault policy read message-service-read
```

Restart Vault without deleting its Docker volume:

```powershell
docker compose -f .\vault\compose.yaml restart vault
```

Check the seal status:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault status
```

Vault should remain initialized but sealed.

Using the Test-VaultAccess function defined above, verify that the secret cannot be accessed while Vault is sealed:

```powershell
Test-VaultAccess `
    -Name "Read while Vault is sealed" `
    -Path "secret/data/message-service" `
    -Token $env:VAULT_TOKEN `
    -ExpectedStatus 503
```

Unseal Vault using two distinct valid key shares:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault operator unseal
```

```powershell
docker compose -f .\vault\compose.yaml exec vault vault operator unseal
```

Verify the final seal status:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault status
```

After unsealing, log in using the administrator token:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault login -method=token -no-print
```

Inspect the existing secret metadata:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault kv metadata get secret/message-service
```

The secret version and creation timestamp should match the values recorded before the restart.

Verify that the application policy is still available:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault policy read message-service-read
```

If the previous application token has expired, create a new restricted token using the procedure in Section 4.7.

Repeat the authorized secret read:

```powershell
Test-VaultAccess `
    -Name "Read own secret after restart" `
    -Path "secret/data/message-service" `
    -Token $env:VAULT_TOKEN `
    -ExpectedStatus 200
```

The expected result confirms that the application secret remains accessible after restart and unseal.

Do not recreate the secret during persistence verification, because doing so would invalidate the comparison.

### 6.4 Verify Required Secret Content

The following procedure verifies that the authorized secret contains the RabbitMQ connection string without displaying its value.

```powershell
$secretResponse = Invoke-RestMethod `
    -Uri "http://127.0.0.1:8200/v1/secret/data/message-service" `
    -Method Get `
    -Headers @{
        "X-Vault-Token" = $env:VAULT_TOKEN
    } `
    -TimeoutSec 15 `
    -ErrorAction Stop

if ([string]::IsNullOrWhiteSpace(
    $secretResponse.data.data.RabbitMqConnectionString
)) {
    throw "RabbitMQ connection string is missing."
}

Write-Host "PASS: Required RabbitMQ secret is available." -ForegroundColor Green

Remove-Variable secretResponse -ErrorAction SilentlyContinue
```

The application startup logs provide additional evidence that the retrieved secret is used by the Message Microservice.

## 7. Limitations and Trade-offs

The implementation is intended for local development and integration verification.

| Limitation | Description |
|---|---|
| HTTP transport | Vault and application communication use HTTP in the local environment |
| Development Token Faucet | Test tokens can contain simulated identities and roles |
| Shared signing key | Both applications use the same symmetric JWT signing key |
| Manual application token management | Expired application tokens must be replaced manually |
| Startup-only secret retrieval | Secrets are retrieved when the application starts |
| Manual Vault unsealing | Two valid key shares are required after restart |
| Single-instance Vault | File-based storage does not provide a highly available cluster |
| Limited endpoint protection | The selected internal publishing operation is protected independently |
| Public presentation endpoints | Other REST and GraphQL endpoints are not comprehensively protected against direct access |
| Local network exposure | Several supporting service ports are published to the host |
| Local RabbitMQ credentials | The integrated configuration uses development broker credentials |
| Limited security verification | The executed scenarios do not constitute comprehensive penetration testing |

The development Token Faucet must not be exposed in a production environment.

The JWT signing key, application tokens, administrator tokens, and unseal keys must not be committed to version control.

Potential production improvements include:

- A dedicated identity provider.
- Asymmetric JWT signing and verification.
- Short-lived service identities.
- TLS for application and Vault communication.
- Automated credential rotation and token renewal.
- Dynamic secret management.
- Restricted network access between services.
- Comprehensive endpoint authorization.
- Vault audit logging.
- Secure centralized monitoring.
- Highly available Vault storage.
- Automated security testing.

These improvements are not part of the current implementation.

## 8. Conclusion

The Message Microservice implements JWT authentication, scope-based authorization, role-based authorization, and centralized secrets management.

The internal publishing operation is protected independently at both the API Gateway and the receiving microservice.

HashiCorp Vault provides restricted access to the RabbitMQ connection string through a dedicated read-only application policy.

Runtime configuration separates sensitive credentials from application source code.

The verification results demonstrate the intended access-control behaviour, successful application secret retrieval, and persistence of Vault configuration across container restarts.

The implementation's current security boundaries and production limitations are documented explicitly.

## 9. Final Vault Verification Results

The final Vault configuration was verified on 29 November 2026.

### 9.1 Verified Configuration

| Configuration | Verified Value |
|---|---|
| Vault version | 1.21.0 |
| Initialized | True |
| Sealed after unsealing | False |
| Seal type | Shamir |
| Key shares | 3 |
| Unseal threshold | 2 |
| Storage backend | File |
| Application token TTL requested | 1 hour |
| Application policy | message-service-read |

### 9.2 Observed Access Control Results

| Test | Expected | Observed | Result |
|---|---|---|---|
| Read own secret after restart | HTTP 200 | HTTP 200 | PASS |
| Invalid token | HTTP 403 | HTTP 403 | PASS |
| Unauthorized secret access | HTTP 403 | HTTP 403 | PASS |
| Unauthorized secret modification | HTTP 403 | HTTP 403 | PASS |

All four final Vault access-control scenarios passed.

### 9.3 Persistence Verification

Vault was restarted and successfully unsealed using the updated Shamir configuration.

The existing RabbitMQ secret remained available after the restart.

The application access policy also remained available.

The secret retained version 1 and its original creation timestamp.

These results demonstrate persistence without recreating the secret.

An earlier sealed-state verification also returned HTTP 503 when attempting to access the secret while Vault was sealed.

### 9.4 Integrated Application Verification

Following container recreation on 29 November 2026, the Message Microservice reported:

```text
RabbitMQ connection string loaded from Vault successfully.
JWT authentication configured successfully.
File upload Saga subscriptions registered successfully.
Application started.
```

The Gateway smoke test suite subsequently completed with:

```text
Passed: 14/14
Failed: 0/14
```

Fluentd also received the application startup and message-processing logs.

These observations confirm successful integration of Vault, JWT authentication, Gateway authorization, and the running Message Microservice.

### 9.5 Related Documentation

- [API Gateway](api-gateway.md)
- [Analysis and Design](analysis-and-design.md)
- [Reliability Measures](reliability-measures.md)
- [Logging Sidecar](logging-sidecar.md)
- [Repository README](../README.md)

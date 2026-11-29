
# W43 – API Gateway

## 1. Overview

The Bizcord Message Microservice uses an Ocelot API Gateway to provide a centralized entry point for client requests.

The gateway handles routing, authentication, authorization and forwarding of user identity information to the downstream service.

The implementation also integrates with the East/West security mechanisms introduced in W45.

## 2. Architecture

```mermaid
flowchart LR
    A[Client] --> B[API Gateway]
    B --> C[Message Microservice]
    C --> D[RabbitMQ]
    E[HashiCorp Vault] --> C
```

| Component | Port | Responsibility |
|---|---|---|
| API Gateway | 8081 | Routing and access control |
| Message Microservice | 8080 | Message management |
| RabbitMQ | 5672 | Asynchronous event communication |
| HashiCorp Vault | 8200 | Secrets management |

The API Gateway and Message Microservice are maintained as separate applications within the same repository.

## 3. Routing Configuration

The routing configuration is located in:

`apps/api-gateway/src/Configuration/ocelot.message.json`

| HTTP Method | Upstream Path | Downstream Path | Authorization |
|---|---|---|---|
| GET | /messages | /api/messages | Scope: message.read |
| POST | /messages | /api/messages | Scope: message.write |
| POST | /internal/messages/publish | /api/messages/publish | Role: internal-service |

The gateway forwards requests to the Message Microservice using `host.docker.internal:8080`.

The routing configuration separates read operations, write operations and restricted internal service operations.

## 4. Authentication and Authorization

### JWT Authentication

The API Gateway uses JWT Bearer authentication.

The following token properties are validated:

- Digital signature using HMAC SHA-256.
- Issuer: bizcord-identity.
- Audience: internal-api.
- Token lifetime.

The signing key is supplied through an environment variable rather than stored in the application source code.

### Scope-Based Authorization

Two scopes are configured:

- `message.read`: Permission to retrieve messages.
- `message.write`: Permission to create messages.

Requests without valid authentication are rejected with HTTP 401.

Authenticated requests without the required scope are rejected with HTTP 403.

### Role-Based Authorization

The internal message publishing endpoint requires the `internal-service` role.

The receiving Message Microservice independently validates the JWT and enforces its `InternalServiceOnly` authorization policy.

The internal endpoint is therefore protected even when accessed directly without passing through the gateway.

Further details are provided in [security.md](security.md).

### Identity Propagation

The gateway removes incoming client-supplied identity headers before forwarding requests.

Ocelot then creates the following headers from validated JWT claims:

| HTTP Header | JWT Claim |
|---|---|
| X-UserId | sub |
| X-Role | role |

This demonstrates how authenticated identity information can be propagated to downstream services.

The Message Microservice reads these headers in the message collection endpoint.

The headers are not used as a replacement for JWT authentication on the protected internal endpoint.

## 5. Design Decisions

Ocelot was selected to separate routing and access control from the business logic of the Message Microservice.

Scope-based authorization provides fine-grained control over read and write operations.

Role-based authorization restricts internal operations to authorized service identities.

The gateway is deployed independently from the Message Microservice, allowing routing and authorization configuration to be maintained separately.

Docker Compose provides a reproducible local integration environment.

## 6. Running the Solution

Run all commands from the repository root using PowerShell.

### Start Vault

```powershell
docker compose -f .\vault\compose.yaml up -d
```

Initialize Vault if necessary and unseal it before starting the Message Microservice.

Configure the RabbitMQ secret, read-only policy and application token according to [security.md](security.md).

The application token must be available through the `VAULT_TOKEN` environment variable.

### Configure the JWT Signing Key

Generate a signing key if one is not already configured:

```powershell
if ([string]::IsNullOrWhiteSpace($env:JWT_SIGNING_KEY)) {
    $keyBytes = New-Object byte[] 32

    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($keyBytes)
    $rng.Dispose()

    $env:JWT_SIGNING_KEY = [Convert]::ToBase64String($keyBytes)
}
```

Both the API Gateway and Message Microservice must use the same signing key.

Use the same PowerShell session when starting both applications.

### Start the Message Microservice

```powershell
docker compose -f .\apps\message-microservice\docker-compose.yml up -d --build
```

### Start the API Gateway

```powershell
docker compose -f .\apps\api-gateway\docker-compose.yml up -d --build
```

### Verify Container Status

```powershell
docker compose -f .\apps\message-microservice\docker-compose.yml ps

docker compose -f .\apps\api-gateway\docker-compose.yml ps
```

The applications are available at:

| Application | URL |
|---|---|
| API Gateway | http://localhost:8081 |
| Gateway Swagger | http://localhost:8081/swagger |
| Message Microservice | http://localhost:8080 |
| Vault UI | http://localhost:8200/ui/ |

## 7. Verification

### Generate Test Tokens

The development Token Faucet generates JWT tokens for local verification.

```powershell
$baseUrl = "http://localhost:8081"

function New-TestToken {
    param (
        [string]$Subject,
        [string]$Role,
        [string]$Scope = ""
    )

    $claims = @{
        sub = $Subject
        role = $Role
    }

    if (-not [string]::IsNullOrWhiteSpace($Scope)) {
        $claims["scope"] = $Scope
    }

    $body = @{
        claims = $claims
    } | ConvertTo-Json

    $result = Invoke-RestMethod `
        -Uri "$baseUrl/faucet" `
        -Method Post `
        -ContentType "application/json" `
        -Body $body

    return $result.value
}

$readToken = New-TestToken `
    -Subject "student-123" `
    -Role "member" `
    -Scope "message.read"

$writeToken = New-TestToken `
    -Subject "student-123" `
    -Role "member" `
    -Scope "message.write"

$internalToken = New-TestToken `
    -Subject "channel-service" `
    -Role "internal-service"
```

### Create a Message Through the Gateway

```powershell
$messageBody = @{
    channelId = "22222222-2222-4222-8222-222222222222"
    authorId = "11111111-1111-4111-8111-111111111111"
    content = "Hello from API Gateway"
} | ConvertTo-Json

$response = Invoke-WebRequest `
    -UseBasicParsing `
    -Uri "$baseUrl/messages" `
    -Method Post `
    -Headers @{ Authorization = "Bearer $writeToken" } `
    -ContentType "application/json" `
    -Body $messageBody

$response.StatusCode
$response.Content
```

Expected result: HTTP 201 Created.

### Retrieve Messages Through the Gateway

```powershell
Invoke-RestMethod `
    -Uri "$baseUrl/messages" `
    -Method Get `
    -Headers @{ Authorization = "Bearer $readToken" }
```

Expected result: HTTP 200 OK and the current message collection.

### Automated Authorization Verification

```powershell
function Test-GatewayRequest {
    param (
        [string]$Name,
        [string]$Method,
        [string]$Path,
        [string]$Token = "",
        [int]$ExpectedStatus,
        [string]$Body = ""
    )

    $headers = @{}

    if (-not [string]::IsNullOrWhiteSpace($Token)) {
        $headers["Authorization"] = "Bearer $Token"
    }

    $parameters = @{
        Uri = "$baseUrl$Path"
        Method = $Method
        Headers = $headers
        UseBasicParsing = $true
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
            Write-Host "FAIL: $Name - Connection error"
            return
        }

        $status = [int]$_.Exception.Response.StatusCode
    }

    if ($status -eq $ExpectedStatus) {
        Write-Host "PASS: $Name - HTTP $status"
    }
    else {
        Write-Host "FAIL: $Name - Expected $ExpectedStatus, got $status"
    }
}

Test-GatewayRequest `
    -Name "GET without token" `
    -Method GET `
    -Path "/messages" `
    -ExpectedStatus 401

Test-GatewayRequest `
    -Name "GET with invalid token" `
    -Method GET `
    -Path "/messages" `
    -Token "invalid-test-token" `
    -ExpectedStatus 401

Test-GatewayRequest `
    -Name "GET with read scope" `
    -Method GET `
    -Path "/messages" `
    -Token $readToken `
    -ExpectedStatus 200

Test-GatewayRequest `
    -Name "GET with write scope" `
    -Method GET `
    -Path "/messages" `
    -Token $writeToken `
    -ExpectedStatus 403

Test-GatewayRequest `
    -Name "POST with read scope" `
    -Method POST `
    -Path "/messages" `
    -Token $readToken `
    -Body $messageBody `
    -ExpectedStatus 403

Test-GatewayRequest `
    -Name "POST with write scope" `
    -Method POST `
    -Path "/messages" `
    -Token $writeToken `
    -Body $messageBody `
    -ExpectedStatus 201

$publishBody = @{
    sender = "channel-service"
    text = "Internal publishing verification"
} | ConvertTo-Json

Test-GatewayRequest `
    -Name "Internal endpoint with member role" `
    -Method POST `
    -Path "/internal/messages/publish" `
    -Token $writeToken `
    -Body $publishBody `
    -ExpectedStatus 403

Test-GatewayRequest `
    -Name "Internal endpoint with internal-service role" `
    -Method POST `
    -Path "/internal/messages/publish" `
    -Token $internalToken `
    -Body $publishBody `
    -ExpectedStatus 200
```

### Verify Identity Propagation

Retrieve messages using the read token and inspect the application logs collected by Fluentd:

```powershell
Invoke-RestMethod `
    -Uri "$baseUrl/messages" `
    -Method Get `
    -Headers @{ Authorization = "Bearer $readToken" }

docker compose -f .\apps\message-microservice\docker-compose.yml logs --tail=50 fluentd
```

Expected identity information:

```text
Gateway UserId: student-123
Gateway Role: member
```

## 8. Manual Test Results

The routing and scope-based authorization implementation was manually tested with the following results:

| Test | Expected Result | Result |
|---|---|---|
| GET without token | 401 Unauthorized | PASS |
| GET with read scope | 200 OK | PASS |
| GET with write scope | 403 Forbidden | PASS |
| POST with read scope | 403 Forbidden | PASS |
| POST with write scope | 201 Created | PASS |

A message was successfully created through the API Gateway with the following identifier:

`9b1fe5d7-d28c-496d-995f-f2587b889d1c`

The internal endpoint was also tested during the W45 security verification.

| Test | Gateway | Direct Microservice |
|---|---|---|
| Missing token | 401 PASS | 401 PASS |
| Invalid token | 401 PASS | 401 PASS |
| Member role | 403 PASS | 403 PASS |
| Internal-service role | 200 PASS | 200 PASS |

All eight internal endpoint security tests passed.

The verification script in Section 7 provides a repeatable procedure for checking the current gateway configuration.

## 9. Limitations and Trade-offs

The implementation is intended for a local educational environment.

- The Token Faucet generates simulated identities and is not a production identity provider.
- JWT authentication uses a shared symmetric signing key.
- The Message Microservice remains directly accessible through its exposed port.
- Public REST operations do not enforce the same authorization policies when accessed directly.
- The message author identifier is supplied in the request body rather than derived from the authenticated identity.
- The gateway currently exposes selected REST operations rather than the complete service API.
- GraphQL and Saga endpoints are not currently routed through the gateway.
- The gateway introduces an additional network hop and a potential point of failure.

Production deployments should use trusted identity providers, secure communication, appropriate network isolation and comprehensive downstream authorization.

## 10. Conclusion

The API Gateway provides centralized routing, JWT authentication, scope-based authorization and role-based authorization.

The implementation separates access control from business logic and demonstrates how gateway security can be combined with downstream service authorization to provide defense in depth.

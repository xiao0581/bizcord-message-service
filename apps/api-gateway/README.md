
# Bizcord – API Gateway

## Overview

The API Gateway provides a centralized entry point for the Bizcord Message Microservice using Ocelot.

It handles request routing, JWT authentication, scope-based authorization, role-based authorization and identity propagation.

## Architecture

```mermaid
flowchart LR
    A[Client] --> B[API Gateway :8081]
    B --> C[Message Microservice :8080]
    C --> D[RabbitMQ]
```

## Technologies

- ASP.NET Core
- Ocelot
- JWT Bearer Authentication
- Docker Compose
- Python integration smoke tests

## Routing Configuration

Routes are configured in:

`src/Configuration/ocelot.message.json`

| Method | Upstream Path | Downstream Path | Required Permission |
|---|---|---|---|
| GET | /messages | /api/messages | message.read |
| POST | /messages | /api/messages | message.write |
| POST | /internal/messages/publish | /api/messages/publish | internal-service role |

Requests are forwarded to the Message Microservice through `host.docker.internal:8080`.

## Security

JWT authentication validates the following properties:

- Token signature
- Issuer: bizcord-identity
- Audience: internal-api
- Token expiration

The signing key is provided through the `JWT_SIGNING_KEY` environment variable.

The gateway and the Message Microservice must use the same signing key.

User identity information is propagated through the following headers:

| Header | JWT Claim |
|---|---|
| X-UserId | sub |
| X-Role | role |

The internal publishing endpoint is independently protected by the receiving Message Microservice.

## Running the Gateway

Run the following commands from the repository root.

Before starting the gateway, configure Vault and start the Message Microservice according to the root README.

Ensure that the JWT signing key is available in the current PowerShell session.

Start the gateway:

```powershell
docker compose -f .\apps\api-gateway\docker-compose.yml up -d --build
```

Check the container status:

```powershell
docker compose -f .\apps\api-gateway\docker-compose.yml ps
```

The gateway is available at:

http://localhost:8081

Swagger is available at:

http://localhost:8081/swagger

## Development Token Faucet

The Token Faucet provides simulated JWT identities for local development and testing.

Endpoint:

`POST /faucet`

Example request:

```json
{
  "claims": {
    "sub": "test-user",
    "role": "member",
    "scope": "message.read"
  }
}
```

The returned token can be supplied in the Authorization header using the Bearer authentication scheme.

The Token Faucet is intended for local development only and must not be exposed in a production environment.

## Integration Smoke Tests

The integration smoke test script is located at:

`tests/smoke.py`

Requirements:

- Python 3
- Running API Gateway
- Running Message Microservice
- Available RabbitMQ instance

Run from the repository root:

```powershell
python .\apps\api-gateway\tests\smoke.py
```

The script verifies 14 scenarios:

| Test Category | Number of Tests |
|---|---:|
| Gateway routing and scope-based authorization | 6 |
| Gateway internal endpoint security | 4 |
| Direct microservice internal endpoint security | 4 |
| Total | 14 |

Expected successful output:

```text
=== Test Summary ===
Passed: 14/14
Failed: 0/14
```

The script returns exit code 0 when all tests pass and exit code 1 when a test fails.

The tests create temporary application data and publish test messages.

## Expected Authorization Behaviour

| Condition | HTTP Status |
|---|---|
| Missing token | 401 Unauthorized |
| Invalid token | 401 Unauthorized |
| Insufficient scope | 403 Forbidden |
| Insufficient role | 403 Forbidden |
| Authorized read request | 200 OK |
| Authorized message creation | 201 Created |
| Authorized internal publishing | 200 OK |

## Stopping the Gateway

```powershell
docker compose -f .\apps\api-gateway\docker-compose.yml down
```

## Limitations

The current gateway configuration is intended for local integration and educational use.

- The Token Faucet simulates authentication.
- JWT signing uses a shared symmetric key.
- Only selected Message Microservice routes are exposed through the gateway.
- GraphQL and Saga endpoints are not routed through the gateway.
- Direct access to public downstream endpoints is not comprehensively restricted.
- Local HTTP communication does not use TLS.

## Further Documentation

- [Project Overview](../../README.md)
- [API Gateway Design and Verification](../../docs/api-gateway.md)
- [Security and Vault Integration](../../docs/security.md)

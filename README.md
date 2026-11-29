
# Bizcord – Message Microservice

## Overview

The Message Microservice is part of Bizcord, a Discord-like system based on a microservice architecture.

The service provides message management, asynchronous event communication, API Gateway integration, reliability mechanisms, service-to-service security, centralized secrets management, Saga orchestration, logging, and GraphQL data access.

The solution separates business logic, infrastructure, messaging, and presentation concerns to support maintainability and independent component development.

## 1. Technologies

| Technology | Purpose |
|---|---|
| C# / ASP.NET Core | Application development |
| RabbitMQ | Asynchronous messaging |
| EasyNetQ | RabbitMQ message client |
| Ocelot | API Gateway |
| Polly | Retry and timeout policies |
| JWT | Authentication and authorization |
| HashiCorp Vault | Secrets management |
| Fluentd | Log collection |
| Hot Chocolate | GraphQL presentation layer |
| Docker Compose | Local container orchestration |
| xUnit and Moq | Automated testing |
| Python | Gateway integration smoke tests |
| JSON | Saga state persistence |

## 2. System Architecture

```mermaid
flowchart TD
    Client[Client] --> Gateway[API Gateway :8081]
    Gateway --> Message[Message Microservice :8080]
    GraphQL[GraphQL Client] --> Message
    Message --> RabbitMQ[RabbitMQ]
    Vault[HashiCorp Vault] --> Message
    Message --> Logging[Docker Logging Driver]
    Logging --> Fluentd[Fluentd Logging Sidecar]
    Message --> Repository[In-Memory Message Repository]
    Message --> Saga[Saga Orchestrator]
    Saga --> State[JSON Saga State Repository]
    Saga <--> RabbitMQ
```

The Message Microservice follows a layered architecture:

- Controllers handle incoming HTTP requests.
- Application services implement business logic.
- Domain entities define business data and validation.
- Infrastructure implements data storage.
- Messaging provides asynchronous communication.
- SharedModels defines shared message contracts.
- Sagas coordinates multi-step workflows and compensations.
- GraphQL provides an alternative presentation layer.

Dependency injection separates business logic from infrastructure implementations.

## 3. Implemented Features

### API Gateway

- Centralized request routing using Ocelot.
- JWT Bearer authentication.
- Scope-based authorization for read and write operations.
- Role-based authorization for internal publishing operations.
- Identity propagation through validated JWT claims.
- Removal of client-supplied identity headers before proxy routing.

### Reliability

- Identification and documentation of potential failure points.
- Polly retry policies for selected transient messaging failures.
- Three retries with exponential delays of 2, 4, and 8 seconds.
- A five-second optimistic timeout for each publish attempt.
- Cancellation token propagation to the message client.

### Security

- Role-based authorization for internal service operations.
- Independent JWT validation at the gateway and receiving service.
- HashiCorp Vault integration.
- KV v2 secrets management.
- Read-only access policy for application secrets.
- Restricted application tokens with a one-hour requested lifetime.
- Runtime configuration through environment variables.

### Data Management

- File Upload Saga using orchestration.
- Asynchronous commands and events through the existing message client.
- Saga correlation using SagaId.
- JSON-based Saga state persistence.
- Forward transactions and compensating transactions.
- Handling of storage quota and channel update failures.
- In-memory duplicate operation protection.

### Logging and GraphQL

- Fluentd logging sidecar.
- Structured application logging.
- Docker Fluentd logging driver.
- GraphQL queries for retrieving all messages or a single message.
- Reuse of the existing application service.
- Separation of presentation and business logic.

## 4. Repository Structure

```text
bizcord-message-service/
├── apps/
│   ├── api-gateway/
│   │   ├── src/
│   │   ├── tests/
│   │   ├── Dockerfile
│   │   ├── docker-compose.yml
│   │   └── README.md
│   └── message-microservice/
│       ├── fluentd/
│       ├── src/
│       ├── Dockerfile
│       └── docker-compose.yml
├── docs/
├── vault/
│   ├── compose.yaml
│   └── config.hcl
├── .gitignore
└── README.md
```

## 5. Prerequisites

- Docker Desktop or Docker Engine with Docker Compose.
- .NET 8 SDK for local Message Microservice development and testing.
- Python 3 for the Gateway integration smoke tests.
- PowerShell for the provided commands.
- Available local ports for the application services.

The Dockerfiles provide the build environments required by the applications.

All commands below are executed from the repository root unless otherwise stated.

The integrated configuration uses local development settings and should be operated in a trusted environment.

## 6. Running the Integrated System

### Step 1 – Start Vault

```powershell
docker compose -f .\vault\compose.yaml up -d
```

Open the Vault UI:

http://localhost:8200/ui/

Initialize Vault only if it has not already been initialized.

For a new installation, configure three Shamir key shares and an unseal threshold of two.

Securely store the generated unseal keys and root token outside the repository.

Do not initialize an existing Vault installation again.

Unseal Vault using any two of the configured key shares before starting the Message Microservice.

Follow [Security Documentation](docs/security.md) to configure:

- The KV v2 secrets engine.
- The RabbitMQ connection string.
- The message-service-read policy.
- A restricted application token.

Starting Vault also creates the shared Docker network used by the Message Microservice.

The Vault Docker volume preserves stored secrets and policies across normal container restarts.

### Step 2 – Configure the Application Token

Log in to Vault using the administrator token:

```powershell
docker compose -f .\vault\compose.yaml exec vault vault login -method=token -no-print
```

Create a restricted application token:

```powershell
$newVaultToken = docker compose -f .\vault\compose.yaml exec -T vault vault token create -policy=message-service-read -no-default-policy -ttl=1h -field=token

if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($newVaultToken)) {
    throw "Vault token creation failed."
}

$env:VAULT_TOKEN = ($newVaultToken -join "").Trim()
```

The read-only policy must already exist before creating the application token.

The application token is supplied at runtime and must not be committed to the repository.

A valid application token is required when starting or recreating the Message Microservice.

### Step 3 – Configure the JWT Signing Key

```powershell
if ([string]::IsNullOrWhiteSpace($env:JWT_SIGNING_KEY)) {
    $keyBytes = New-Object byte[] 32

    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()

    $rng.GetBytes($keyBytes)

    $rng.Dispose()

    $env:JWT_SIGNING_KEY = [Convert]::ToBase64String($keyBytes)
}
```

Both applications must use the same signing key.

Keep the same PowerShell session when starting the services.

If the signing key is changed, both applications must be recreated with the updated configuration.

The signing key must not be committed to the repository.

### Step 4 – Start the Message Microservice

```powershell
docker compose -f .\apps\message-microservice\docker-compose.yml up -d --build
```

This starts:

- RabbitMQ.
- Fluentd.
- Message Microservice.

The Message Microservice retrieves the RabbitMQ connection string from Vault during startup.

RabbitMQ health checks control the startup dependency.

### Step 5 – Start the API Gateway

```powershell
docker compose -f .\apps\api-gateway\docker-compose.yml up -d --build
```

The API Gateway forwards configured requests to the Message Microservice through `host.docker.internal:8080`.

### Step 6 – Verify Container Status

```powershell
docker compose -f .\vault\compose.yaml ps

docker compose -f .\apps\message-microservice\docker-compose.yml ps

docker compose -f .\apps\api-gateway\docker-compose.yml ps
```

The following containers should be running:

| Container | Expected Status |
|---|---|
| Vault | Running and unsealed |
| RabbitMQ | Running and healthy |
| Fluentd | Running |
| Message Microservice | Running |
| API Gateway | Running |

Check the Message Microservice startup logs:

```powershell
docker compose -f .\apps\message-microservice\docker-compose.yml logs --tail=100 message-service
```

Expected startup messages include:

```text
RabbitMQ connection string loaded from Vault successfully.
JWT authentication configured successfully.
File upload Saga subscriptions registered successfully.
```

## 7. Service Endpoints

| Service | Address |
|---|---|
| API Gateway | http://localhost:8081 |
| API Gateway Swagger | http://localhost:8081/swagger |
| Message Microservice | http://localhost:8080 |
| Message Microservice Swagger | http://localhost:8080/swagger |
| GraphQL | http://localhost:8080/graphql |
| RabbitMQ Management | http://localhost:15672 |
| Vault UI | http://localhost:8200/ui/ |

### API Gateway Routes

| Method | Upstream Endpoint | Downstream Endpoint | Required Permission |
|---|---|---|---|
| GET | /messages | /api/messages | message.read |
| POST | /messages | /api/messages | message.write |
| POST | /internal/messages/publish | /api/messages/publish | internal-service role |

### Development Token Faucet

The development Token Faucet is available at:

`POST http://localhost:8081/faucet`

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

The returned JWT can be supplied in the Authorization header using the Bearer authentication scheme.

The Token Faucet is intended for local development and must not be exposed in a production environment.

See [API Gateway Documentation](docs/api-gateway.md) for token generation and authorization verification.

## 8. Standard Message Workflow

1. A client sends a message creation request.
2. MessagesController receives the request.
3. MessageService creates and validates the message.
4. The Message Repository stores the message.
5. MessageService publishes MessagePostedEvent.
6. RabbitMQ distributes the event.
7. MessageSubscriber receives and logs the event.

The shared MessagePostedEvent contains:

- MessageId
- ChannelId
- AuthorId
- Content
- PostedAt

The current Message Repository uses in-memory storage.

### Message Flow

```mermaid
sequenceDiagram
    participant Client
    participant Gateway
    participant Controller
    participant MessageService
    participant Repository
    participant RabbitMQ
    participant Subscriber

    Client->>Gateway: POST /messages with JWT
    Gateway->>Gateway: Authenticate and authorize
    Gateway->>Controller: POST /api/messages
    Controller->>MessageService: Create message
    MessageService->>Repository: Store message
    MessageService->>RabbitMQ: Publish MessagePostedEvent
    RabbitMQ-->>Subscriber: Deliver event
    MessageService-->>Controller: Created message
    Controller-->>Gateway: HTTP 201 Created
    Gateway-->>Client: HTTP 201 Created
```

### Reliability Mechanisms

Message publishing uses a Polly retry policy combined with an optimistic timeout policy.

Each publish attempt receives its own five-second timeout and cancellation token.

Selected transient failures are retried up to three times with delays of:

- 2 seconds.
- 4 seconds.
- 8 seconds.

Retry behavior improves resilience against temporary messaging failures but does not guarantee successful delivery or exactly-once processing.

Message persistence and event publishing remain separate operations.

See:

- [Failure Points](docs/failure-points.md)
- [Reliability Measures](docs/reliability-measures.md)

## 9. File Upload Saga

The Saga coordinates a file upload workflow that may exceed the available storage quota or encounter a failure during channel activity updates.

The implementation uses a central orchestrator and the existing IMessageClient.

| Service Responsibility | Forward Transaction | Compensation |
|---|---|---|
| File Storage | Store temporary file | Delete temporary file |
| Storage Quota | Reserve storage quota | Release storage quota |
| Message | Create attachment message | Retract attachment message |
| Channel | Update channel activity | Revert channel activity |

Each workflow has a unique SagaId.

The Saga Orchestrator persists its progress between messages through the Saga State Repository.

The business handlers simulate separate service responsibilities within the same application.

### Saga Endpoints

| Method | Endpoint |
|---|---|
| POST | /api/sagas/file-upload |
| GET | /api/sagas/file-upload/{sagaId} |
| POST | /api/sagas/testing/fail-next-channel-update |

Starting a Saga returns HTTP 202 Accepted.

The client retrieves the current workflow status using the generated SagaId.

The channel failure simulation endpoint is available in the Development environment.

### Workflow States

A completed forward workflow produces the Completed status.

A failed forward workflow whose required compensating operations succeed produces the Compensated status.

A Compensated status represents successful recovery from a business failure, rather than successful completion of the original business operation.

### Integration Verification

The following scenarios were successfully verified on 29 November 2026.

| Scenario | Expected Status | Observed Status |
|---|---|---|
| Successful 4 MiB file upload | Completed | Completed |
| Oversized 20 MiB file upload | Compensated | Compensated |
| Channel update failure | Compensated | Compensated |

The storage quota rejection scenario successfully deleted the temporary file.

The channel update failure scenario successfully reported all four compensation operations:

- Channel activity reversal.
- Attachment message retraction.
- Storage quota release.
- Temporary file deletion.

Detailed workflow diagrams, message contracts, compensation logic, and a reproducible PowerShell verification script are available in [Saga Workflow Documentation](docs/saga-workflow.md).

## 10. Security Verification

The internal publishing endpoint is protected at both the API Gateway and the Message Microservice.

JWT validation checks:

- Token signature.
- Token issuer.
- Token audience.
- Token expiration.
- Required authorization claims.

The gateway removes incoming client-supplied identity headers before the Ocelot proxy pipeline.

Identity headers are populated from validated JWT claims for configured routes.

| Header | JWT Claim |
|---|---|
| X-UserId | sub |
| X-Role | role |

### Gateway Routing and Authorization

The following results were verified on 29 November 2026.

| Test | Observed Status |
|---|---|
| GET without token | HTTP 401 |
| GET with invalid token | HTTP 401 |
| GET with read scope | HTTP 200 |
| GET with write scope | HTTP 403 |
| POST with read scope | HTTP 403 |
| POST with write scope | HTTP 201 |

### Internal Endpoint Security

| Test | Gateway | Direct Microservice |
|---|---|---|
| Missing token | HTTP 401 | HTTP 401 |
| Invalid token | HTTP 401 | HTTP 401 |
| Member role | HTTP 403 | HTTP 403 |
| Internal-service role | HTTP 200 | HTTP 200 |

All eight internal endpoint security tests passed.

Independent validation at the receiving service prevents unauthorized access to the protected internal endpoint when the API Gateway is bypassed.

### Vault Verification

The Message Microservice successfully retrieved its RabbitMQ connection string from Vault during application startup.

Vault verification also covered:

- Authorized access to the application secret.
- Rejection of invalid application credentials.
- Rejection of access to unrelated secrets.
- Rejection of unauthorized secret modifications.
- Secret persistence across container restarts.

See [Security Documentation](docs/security.md) for configuration and repeatable verification procedures.

## 11. Logging Verification

Application logging is separated from log collection and forwarding.

The Message Microservice writes logs to standard output.

The Docker Fluentd logging driver forwards these logs to the Fluentd container.

Generate application activity:

```powershell
Invoke-RestMethod -Uri "http://localhost:8080/api/messages" -Method Get
```

Inspect the collected logs:

```powershell
docker compose -f .\apps\message-microservice\docker-compose.yml logs --tail=50 fluentd
```

Expected log evidence includes:

```text
bizcord.message-service
Fetching all messages.
```

The Fluentd container collects application logs without requiring the business logic to communicate directly with Fluentd.

Runtime verification confirmed that Fluentd received message retrieval, storage, publishing, and subscription logs.

See [Logging Sidecar Documentation](docs/logging-sidecar.md).

## 12. GraphQL Verification

The GraphQL presentation layer uses Hot Chocolate and reuses the existing application service.

The available query operations are:

| Query | Description |
|---|---|
| messages | Retrieves all messages |
| message(id) | Retrieves a message by its identifier |

Open:

http://localhost:8080/graphql

Execute the following query:

```graphql
query {
  messages {
    id
    content
  }
}
```

The response should contain only the requested message fields.

The same query can be executed using PowerShell:

```powershell
$body = @{
    query = "{ messages { id content } }"
} | ConvertTo-Json

$result = Invoke-RestMethod `
    -Uri "http://localhost:8080/graphql" `
    -Method Post `
    -ContentType "application/json" `
    -Body $body `
    -ErrorAction Stop

$result | ConvertTo-Json -Depth 10

if ($result.errors) {
    throw "GraphQL verification failed."
}
```

Run the Gateway smoke tests before executing this query to populate the in-memory repository with test data.

GraphQL verification confirmed that the query returned the message created through the API Gateway.

GraphQL and REST reuse the existing application service and repository.

See [GraphQL Documentation](docs/graphql.md).

## 13. Automated Tests

### Build the Message Microservice

```powershell
dotnet build ".\apps\message-microservice\src\MessageMicroservice\MessageMicroservice.sln" --configuration Release
```

### Run the Message Microservice Test Suite

The automated tests are intended to run independently of the integrated Vault configuration.

If Vault environment variables are present in the current PowerShell session, they must be temporarily removed to isolate the test process from external secrets management.

The following script preserves the current configuration, executes the tests, and restores the original environment variables.

```powershell
$savedVaultToken = $env:VAULT_TOKEN
$savedVaultAddr = $env:VAULT_ADDR

try {
    # Isolate the automated test environment.
    Remove-Item Env:VAULT_TOKEN -ErrorAction SilentlyContinue

    Remove-Item Env:VAULT_ADDR -ErrorAction SilentlyContinue

    dotnet test ".\apps\message-microservice\src\MessageMicroservice\MessageMicroservice.sln" --configuration Release --no-build

    if ($LASTEXITCODE -ne 0) {
        throw "Automated tests failed."
    }
}
finally {
    # Restore the integrated runtime configuration.
    $env:VAULT_TOKEN = $savedVaultToken

    $env:VAULT_ADDR = $savedVaultAddr
}
```

The test suite covers:

- Message service behavior.
- API contract verification.
- Message creation.
- Message persistence.
- Message retrieval.
- Event publishing behavior.

### Gateway Integration Smoke Tests

Start the integrated Docker environment before running the Gateway smoke tests.

```powershell
python .\apps\api-gateway\tests\smoke.py
```

The script verifies:

| Test Category | Number of Scenarios |
|---|---:|
| Gateway routing and scope authorization | 6 |
| Gateway internal endpoint security | 4 |
| Direct microservice internal endpoint security | 4 |
| Total | 14 |

Expected successful output:

```text
=== Test Summary ===
Passed: 14/14
Failed: 0/14
```

The script returns a non-zero exit code when verification fails.

### Saga Integration Tests

The Saga verification procedure is available in [Saga Workflow Documentation](docs/saga-workflow.md).

The procedure covers successful execution, storage quota rejection, and channel update failure.

These tests verify the reported Saga state and compensation outcomes.

### Verification Summary

The following results were observed on 29 November 2026.

| Verification Category | Passed | Failed |
|---|---:|---:|
| Unit Tests | 7 | 0 |
| Contract Tests | 1 | 0 |
| API Integration Tests | 2 | 0 |
| Gateway Routing and Authorization | 6 | 0 |
| East/West Security | 8 | 0 |
| Saga Integration Scenarios | 3 | 0 |
| GraphQL Verification | 1 | 0 |
| Total | 28 | 0 |

Additional runtime checks confirmed:

- Successful Release build.
- Successful Docker container startup.
- RabbitMQ health check.
- Vault secret retrieval.
- JWT configuration.
- Saga subscription registration.
- Fluentd log collection.

These results represent the executed local verification scenarios and do not constitute comprehensive production reliability or security testing.

## 14. Stopping the System

Stop the applications in reverse startup order:

```powershell
docker compose -f .\apps\api-gateway\docker-compose.yml down

docker compose -f .\apps\message-microservice\docker-compose.yml down

docker compose -f .\vault\compose.yaml down
```

Do not use the `-v` option when Vault data must be preserved.

Vault must be unsealed again after restarting.

The in-memory Message Repository and simulated Saga business data are not preserved across application restarts.

The current local Saga state storage is not mounted as a dedicated persistent Docker volume.

## 15. Limitations and Trade-offs

The implementation is intended for local development and integration verification.

Current limitations include:

- The Message Repository uses in-memory storage.
- Saga business handlers simulate separate services inside one application.
- Saga state uses local JSON files.
- Saga state files are not stored in a dedicated persistent Docker volume.
- State persistence and message publishing are not atomic.
- There is no Transactional Outbox or durable inbox implementation.
- Retry policies do not guarantee exactly-once message delivery.
- In-memory duplicate operation protection does not survive application restarts.
- The Token Faucet is a development authentication mechanism.
- JWT signing uses a shared symmetric key.
- Public REST and GraphQL endpoints are not comprehensively protected against direct access.
- GraphQL and Saga endpoints are not currently routed through the API Gateway.
- Vault uses HTTP for local development.
- Vault secrets are retrieved during application startup.
- Application credential renewal is not automated.
- Fluentd writes collected logs to its console rather than persistent centralized storage.
- GraphQL currently provides read operations only.

Production deployments would require durable storage, stronger service identity management, secure transport, automated credential rotation, restricted network access, centralized log storage, and more comprehensive recovery mechanisms.

## 16. Documentation

| Topic | Documentation |
|---|---|
| System Analysis and Design | [Analysis and Design](docs/analysis-and-design.md) |
| API Gateway | [API Gateway](docs/api-gateway.md) |
| Failure Analysis | [Failure Points](docs/failure-points.md) |
| Reliability | [Reliability Measures](docs/reliability-measures.md) |
| Security | [Security and Vault](docs/security.md) |
| Data Management | [Saga Workflow](docs/saga-workflow.md) |
| Logging | [Logging Sidecar](docs/logging-sidecar.md) |
| GraphQL | [GraphQL Presentation Layer](docs/graphql.md) |
| Gateway Configuration and Operation | [Gateway README](apps/api-gateway/README.md) |

The documentation describes the implementation decisions, verification procedures, observed test results, and current limitations.

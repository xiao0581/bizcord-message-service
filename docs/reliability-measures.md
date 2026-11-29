
# Reliability Measures — Message Microservice

## 1. Overview

The Bizcord Message Microservice uses asynchronous messaging to communicate with other services and coordinate distributed workflows.

RabbitMQ availability is an important dependency because message creation and Saga operations rely on successful message publication.

The implementation uses Polly retry and timeout policies to mitigate selected transient messaging failures.

This document describes the reliability mechanisms, architectural decisions, observed failure behavior, verification procedures, and remaining limitations.

## 2. Architecture and Design

Reliability policies are implemented in:

`Messaging/EasyNetQMessageClient.cs`

The EasyNetQMessageClient implements the IMessageClient abstraction and handles communication with RabbitMQ.

The policies are implemented at the messaging infrastructure boundary rather than in the application service.

```mermaid
flowchart TD
    A[MessagesController] --> B[MessageService]
    B --> C[Message Repository]
    B --> D[IMessageClient]
    D --> E[EasyNetQMessageClient]
    E --> F[Polly Retry Policy]
    F --> G[Polly Timeout Policy]
    G --> H[RabbitMQ]
```

The retry and timeout policies wrap only the message publishing operation.

They do not wrap the complete MessageService.CreateAsync() method.

This design avoids repeating the repository insertion during an internal publishing retry.

It also separates messaging infrastructure concerns from business logic.

## 3. Implemented Reliability Policies

### 3.1 Retry Policy

The retry policy handles the following exception types:

| Exception | Description |
|---|---|
| BrokerUnreachableException | The RabbitMQ broker cannot be reached |
| AlreadyClosedException | The connection or channel is already closed |
| IOException | An input or output operation fails |
| TimeoutException | An operation exceeds its timeout |
| TimeoutRejectedException | Polly rejects an operation after a timeout |

Failed publishing operations are retried up to three times.

The delay between attempts increases exponentially.

| Attempt | Delay Before Attempt |
|---|---:|
| Initial attempt | 0 seconds |
| Retry 1 | 2 seconds |
| Retry 2 | 4 seconds |
| Retry 3 | 8 seconds |

The delay is calculated using the following expression:

```csharp
TimeSpan.FromSeconds(Math.Pow(2, attempt))
```

The retry policy allows temporary failures to recover without retrying indefinitely.

Each retry records the retry number, delay, exception type, and exception message.

Example retry log format:

```text
[Retry] Attempt 1/3. Waiting 2 seconds. Error: TimeoutRejectedException: ...
```

The exception type and message depend on the actual failure.

### 3.2 Timeout Policy

Each publishing attempt uses a five-second optimistic timeout.

```csharp
var timeoutPolicy = Policy.TimeoutAsync(
    TimeSpan.FromSeconds(5),
    TimeoutStrategy.Optimistic);
```

The cancellation token provided by Polly is passed to EasyNetQ.

```csharp
await _publishPolicy.ExecuteAsync(
    cancellationToken =>
        _bus.PubSub.PublishAsync(
            message,
            cancellationToken),
    CancellationToken.None);
```

The optimistic timeout relies on the underlying publishing operation responding to cancellation.

It requests cancellation after the configured duration rather than forcibly terminating the operation.

### 3.3 Policy Composition

The retry policy wraps the timeout policy.

```csharp
_publishPolicy = Policy.WrapAsync(
    retryPolicy,
    timeoutPolicy);
```

This arrangement gives each publishing attempt its own timeout.

```mermaid
flowchart TD
    A[Publish Message] --> B[Retry Policy]
    B --> C[Five-second Timeout Policy]
    C --> D[EasyNetQ Publish]
    D --> E{Operation Successful?}
    E -->|Yes| F[Return Success]
    E -->|No| G{Retryable Failure and Retries Remaining?}
    G -->|Yes| H[Exponential Delay]
    H --> C
    G -->|No| I[Propagate Exception]
```

The policy allows one initial attempt and up to three retries.

The total configured retry delay is:

```text
2 + 4 + 8 = 14 seconds
```

If all four attempts consume their full configured timeout, the nominal execution duration is:

```text
(4 × 5) + 14 = 34 seconds
```

This is an illustrative duration based on the configured policies, not a guaranteed upper bound on the complete HTTP request.

Actual execution time depends on the failure type, cancellation behavior, scheduling, and infrastructure overhead.

## 4. Message Creation and Event Publication

The MessageService.CreateAsync() method performs the following operations:

1. Creates and validates a new Message entity.
2. Adds the message to the repository.
3. Records successful message storage.
4. Publishes a MessagePostedEvent through IMessageClient.
5. Records successful event publication.
6. Returns the created message.

```mermaid
sequenceDiagram
    participant Client
    participant Controller
    participant Service
    participant Repository
    participant MessageClient
    participant RabbitMQ

    Client->>Controller: POST /api/messages
    Controller->>Service: CreateAsync()
    Service->>Repository: Add(message)
    Service->>MessageClient: PublishAsync(event)

    loop Initial attempt and eligible retries
        MessageClient->>RabbitMQ: Publish event
    end

    alt Publishing succeeds
        MessageClient-->>Service: Success
        Service-->>Controller: Created message
        Controller-->>Client: HTTP 201 Created
    else Publishing fails
        MessageClient-->>Service: Exception
        Service-->>Controller: Exception
        Controller-->>Client: HTTP 500 Internal Server Error
    end
```

The repository insertion occurs before event publication.

If publishing fails after all retry attempts have been exhausted, the message remains in the in-memory repository.

The current implementation does not automatically remove the stored message or persist the failed event for later publication.

This behavior represents a remaining consistency risk.

## 5. Observed Verification Results

The reliability implementation was previously verified using a running Message Microservice and RabbitMQ.

Three scenarios were executed.

### 5.1 Normal Operation

RabbitMQ was running when a POST request was sent to:

`/api/messages`

Observed result:

- The message was created and stored.
- The associated event was published.
- The message subscriber logged the received message.

Result: Successful operation.

### 5.2 RabbitMQ Unavailable

RabbitMQ was stopped while the Message Microservice remained running.

Another POST request was sent to:

`/api/messages`

Observed result:

- The publishing operation encountered a failure.
- Polly executed three retries.
- Retry delays were 2, 4, and 8 seconds.
- TimeoutRejectedException triggered the retries.
- After the retry attempts were exhausted, the request ended with an unhandled TimeoutRejectedException.

Result: The configured retry and timeout behavior was observed.

The unsuccessful HTTP request represents the expected failure behavior for this scenario.

The current implementation does not provide a custom HTTP response for exhausted publishing retries. An unhandled publishing exception normally produces HTTP 500 Internal Server Error.

### 5.3 RabbitMQ Recovery

RabbitMQ was restarted.

A new POST request was sent after the broker became available.

Observed result:

- The API successfully returned the newly created message.
- The response contained the message identifier and content.

Result: Successful processing of a new request after recovery.

This verifies recovery for subsequent requests.

It does not verify successful recovery during an active retry sequence or automatic republication of events from previously failed requests.

### 5.4 Observed Results Summary

| Scenario | Observed Behavior | Result |
|---|---|---|
| RabbitMQ available | Message publication and subscriber delivery succeeded | Pass |
| RabbitMQ unavailable | Three retries occurred before the publishing exception propagated | Pass |
| RabbitMQ restored | A subsequent message creation request succeeded | Pass |

The above results represent previously executed verification scenarios.

The reproducible procedure below provides a method for repeating these scenarios against the current integrated environment.

## 6. Reproducible Integration Verification

### 6.1 Prerequisites

Start the integrated system according to the root README.

The following components must be running:

- HashiCorp Vault.
- RabbitMQ.
- Fluentd.
- Message Microservice.

The runtime environment variables VAULT_TOKEN and JWT_SIGNING_KEY must be available in the PowerShell session because the Docker Compose configuration references them.

Execute the verification in an isolated local environment.

Do not execute the broker failure scenario in a shared or production environment.

The procedure temporarily stops RabbitMQ and can interrupt other messaging operations.

The direct Message Microservice endpoint is used to isolate messaging reliability from Gateway authentication and proxy behavior.

### 6.2 Complete Verification Script

Run the following PowerShell script from the repository root.

```powershell
$composeFile = ".\apps\message-microservice\docker-compose.yml"
$baseUrl = "http://localhost:8080"
$runId = [Guid]::NewGuid().ToString("N")
$startedAt = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ")

if ([string]::IsNullOrWhiteSpace($env:VAULT_TOKEN) -or
    [string]::IsNullOrWhiteSpace($env:JWT_SIGNING_KEY)) {
    throw "Runtime environment variables are missing."
}

function New-MessageRequest {
    param (
        [string]$Content
    )

    return @{
        channelId = [Guid]::NewGuid().ToString()
        authorId = [Guid]::NewGuid().ToString()
        content = $Content
    } | ConvertTo-Json
}

function Send-TestMessage {
    param (
        [string]$Content
    )

    $body = New-MessageRequest -Content $Content

    return Invoke-WebRequest `
        -UseBasicParsing `
        -Uri "$baseUrl/api/messages" `
        -Method Post `
        -ContentType "application/json" `
        -Body $body `
        -TimeoutSec 90 `
        -ErrorAction Stop
}

function Assert-CreatedMessage {
    param (
        $Response,
        [string]$ExpectedContent
    )

    if ([int]$Response.StatusCode -ne 201) {
        throw "Expected HTTP 201 Created."
    }

    $message = $Response.Content | ConvertFrom-Json

    if (-not $message.id) {
        throw "The returned message identifier is missing."
    }

    if ($message.content -ne $ExpectedContent) {
        throw "The returned message content is incorrect."
    }

    return $message
}

function Wait-RabbitMqHealthy {
    $deadline = (Get-Date).AddSeconds(120)

    while ((Get-Date) -lt $deadline) {

        $containerId = docker compose `
            -f $composeFile ps -q rabbitmq

        if ($LASTEXITCODE -eq 0 -and $containerId) {

            $health = docker inspect `
                --format '{{.State.Health.Status}}' `
                $containerId

            if ($LASTEXITCODE -eq 0 -and
                $health -eq "healthy") {
                return
            }
        }

        Start-Sleep -Seconds 2
    }

    throw "RabbitMQ did not become healthy."
}

# Verify the initial broker state.

Wait-RabbitMqHealthy

# Scenario 1: Normal message creation.

Write-Host "`n=== Scenario 1: Normal Operation ==="

$normalContent = "Reliability normal $runId"

$response = Send-TestMessage `
    -Content $normalContent

$message = Assert-CreatedMessage `
    -Response $response `
    -ExpectedContent $normalContent

$message | ConvertTo-Json -Depth 5

Write-Host `
    "PASS: Normal message creation." `
    -ForegroundColor Green

# Scenario 2: RabbitMQ failure.

Write-Host "`n=== Scenario 2: RabbitMQ Unavailable ==="

try {
    docker compose -f $composeFile stop rabbitmq

    if ($LASTEXITCODE -ne 0) {
        throw "Failed to stop RabbitMQ."
    }

    # Allow the existing connection to observe the outage.
    Start-Sleep -Seconds 3

    $failureContent = "Reliability failure $runId"
    $failureStatus = $null

    try {
        $response = Send-TestMessage `
            -Content $failureContent

        $failureStatus = [int]$response.StatusCode
    }
    catch {
        if ($null -eq $_.Exception.Response) {
            throw
        }

        $failureStatus = `
            [int]$_.Exception.Response.StatusCode
    }

    Write-Host "HTTP status: $failureStatus"

    if ($failureStatus -ne 500) {
        throw "Expected HTTP 500 during the broker outage."
    }

    Write-Host `
        "PASS: Publishing failure propagated to the API." `
        -ForegroundColor Green

    # Inspect retry evidence generated during this run.
    docker compose -f $composeFile logs `
        --since $startedAt message-service

    if ($LASTEXITCODE -ne 0) {
        throw "Failed to retrieve application logs."
    }
}
finally {
    # Restore RabbitMQ even when verification fails.
    docker compose -f $composeFile start rabbitmq

    if ($LASTEXITCODE -ne 0) {
        throw "Failed to restart RabbitMQ."
    }
}

# Scenario 3: Recovery after the broker restarts.

Write-Host "`n=== Scenario 3: RabbitMQ Recovery ==="

Wait-RabbitMqHealthy

# Allow time for the messaging client to reconnect.
Start-Sleep -Seconds 10

$recoveryContent = "Reliability recovery $runId"

$response = Send-TestMessage `
    -Content $recoveryContent

$message = Assert-CreatedMessage `
    -Response $response `
    -ExpectedContent $recoveryContent

$message | ConvertTo-Json -Depth 5

Write-Host `
    "PASS: Message creation after RabbitMQ recovery." `
    -ForegroundColor Green

# Inspect application logs for all three scenarios.

Write-Host "`n=== Application Logs ==="

docker compose -f $composeFile logs `
    --since $startedAt message-service

# Inspect the independently collected logs.

Write-Host "`n=== Fluentd Logs ==="

docker compose -f $composeFile logs `
    --since $startedAt fluentd

Write-Host "`nHTTP verification completed."
Write-Host "Review retry and subscriber evidence in the logs."
```

### 6.3 Expected Results

| Scenario | Expected HTTP Result | Expected Application Behavior |
|---|---:|---|
| Normal operation | 201 | Message created and event published |
| RabbitMQ unavailable | 500 | Publishing retries followed by an exception |
| RabbitMQ recovered | 201 | A new message is created and published |

The script automatically verifies the HTTP results and the returned message identifiers and content for successful requests.

The retry sequence and subscriber delivery must be verified using the application logs.

During the RabbitMQ outage, the expected retry evidence is:

```text
[Retry] Attempt 1/3. Waiting 2 seconds.
[Retry] Attempt 2/3. Waiting 4 seconds.
[Retry] Attempt 3/3. Waiting 8 seconds.
```

The exact exception type and additional log details may differ depending on the broker connection state.

After RabbitMQ recovery, the application logs should show successful message storage and event publication for the new request.

The subscriber logs should contain the unique normal-operation and recovery message content generated by the script.

The Fluentd logs should contain the corresponding application log records.

If the recovery request fails, inspect the RabbitMQ and Message Microservice logs before attempting another request.

A healthy RabbitMQ container does not guarantee that every client connection has already recovered.

The procedure does not restart the Message Microservice, allowing recovery of the existing messaging client to be evaluated.

The procedure does not automatically retry failed HTTP POST requests because the standard message creation endpoint does not provide request-level idempotency.

## 7. Logging and Observability

The reliability mechanisms provide visibility into messaging failures through application logs.

The retry policy records:

- Retry number.
- Retry delay.
- Exception type.
- Exception message.

The application service records:

- Successful message storage.
- Successful event publication.
- Message retrieval.
- Message updates and deletions.
- Selected application warnings.

Docker forwards application logs to the Fluentd logging sidecar.

This separates application execution from log collection.

The collected logs can be inspected with:

```powershell
docker compose -f .\apps\message-microservice\docker-compose.yml logs --tail=100 fluentd
```

Retry logs help identify temporary RabbitMQ failures and unsuccessful publishing operations.

Message storage and publication logs also help distinguish between data persistence and event delivery.

The current implementation does not include automated alerting, distributed tracing, or persistent centralized log storage.

## 8. Design Decisions and Trade-offs

### Retry at the Infrastructure Boundary

The retry policy is implemented inside EasyNetQMessageClient because messaging failures originate from communication with RabbitMQ.

Applying retries at this boundary avoids placing infrastructure-specific retry behavior inside the application service.

It also avoids repeating the repository insertion during individual publishing retries.

### Exponential Backoff

Increasing delays reduce the frequency of repeated requests to an unavailable broker.

This gives the infrastructure time to recover.

However, retry delays increase the response time experienced by the caller.

The current policy does not include randomized jitter.

### Per-attempt Timeout

Each publishing attempt receives an independent timeout.

This requests cancellation when a publishing attempt takes longer than expected.

The optimistic timeout requires cooperation from the underlying operation and does not guarantee forced termination.

### Bounded Retries

The implementation limits retries to three additional attempts.

This avoids retrying indefinitely when RabbitMQ remains unavailable.

After the configured attempts are exhausted, the exception is propagated.

This design does not provide a Circuit Breaker, fallback response, or durable background retry mechanism.

### Separation of Business and Infrastructure Logic

The application service depends on IMessageClient rather than directly implementing RabbitMQ communication.

This allows the messaging infrastructure and reliability policies to evolve independently of message management logic.

It also supports replacing messaging dependencies during automated testing.

## 9. Remaining Limitations

The implemented reliability mechanisms reduce the impact of selected temporary failures but do not eliminate all reliability risks.

| Limitation | Consequence |
|---|---|
| Non-atomic message storage and event publication | A message may remain stored after event publication fails |
| No Transactional Outbox | Failed events are not durably recorded for subsequent publication |
| No durable background retry | Events are not automatically resent after retries are exhausted |
| No request-level idempotency | Repeated HTTP requests may create duplicate messages |
| No durable consumer deduplication | Duplicate event deliveries may cause repeated processing |
| No Circuit Breaker | New requests may continue attempting to publish during prolonged outages |
| Optimistic cancellation | Timeout behavior depends on cooperative cancellation |
| Unhandled publishing exceptions | Exhausted retries normally result in HTTP 500 |
| In-memory message storage | Messages are lost when the application restarts |
| Repository concurrency risks | Concurrent access to the shared collection remains unresolved |
| Limited reliability verification | Recovery during an active retry sequence has not been verified |

The current reliability implementation does not guarantee exactly-once message delivery or atomic consistency between stored messages and published events.

Potential improvements include:

- Persistent message storage.
- Transactional Outbox.
- Durable event deduplication.
- Request-level idempotency keys.
- Circuit Breaker policies.
- Randomized retry jitter.
- Explicit exception handling.
- Automated fault injection tests.
- Monitoring and alerting.

These improvements are not part of the current implementation.

## 10. Conclusion

The Message Microservice implements reliability mechanisms through Polly retry and optimistic timeout policies at the messaging infrastructure boundary.

The previous verification demonstrated successful message publication, retry behavior during RabbitMQ unavailability, and successful processing of a new request after broker recovery.

The implementation provides bounded retries and visibility into publishing failures while maintaining separation between business logic and messaging infrastructure.

Remaining consistency, persistence, concurrency, and delivery risks are documented explicitly.

## 11. Related Documentation

- [Failure Points](failure-points.md)
- [Analysis and Design](analysis-and-design.md)
- [Saga Workflow](saga-workflow.md)
- [Logging Sidecar](logging-sidecar.md)
- [Repository README](../README.md)

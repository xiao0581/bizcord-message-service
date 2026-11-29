
# W47 – Logging Sidecar

## 1. Overview

The Bizcord Message Microservice implements the Sidecar pattern using Fluentd to separate log collection from application business logic.

The application produces logs through the ASP.NET Core logging framework. Docker forwards the container logs to Fluentd, which collects and outputs them independently.

## 2. Architecture

```mermaid
flowchart LR
    A[Message Microservice] --> B[Standard Output]
    B --> C[Docker Fluentd Logging Driver]
    C --> D[Fluentd Sidecar]
    D --> E[Fluentd Console]
```

The Message Microservice is responsible for business operations and producing application logs.

Fluentd is responsible for receiving and forwarding logs without introducing a direct dependency on Fluentd into the application code.

## 3. Implementation

### Application Logging

The MessageService uses ILogger to record application operations, including:

- Retrieving messages.
- Creating messages.
- Publishing message events.
- Updating messages.
- Deleting messages.
- Reporting unsuccessful operations.

Structured logging is used to include relevant identifiers, such as MessageId and ChannelId.

### Docker Logging Driver

The Message Microservice uses the Fluentd logging driver configured in docker-compose.yml.

```yaml
logging:
  driver: fluentd
  options:
    fluentd-address: "localhost:24224"
    fluentd-async: "true"
    tag: "bizcord.message-service"
```

The Docker logging driver forwards container output to the Fluentd service.

Asynchronous mode reduces the startup dependency on an immediately available Fluentd connection.

### Fluentd Configuration

The Fluentd configuration is located at:

`apps/message-microservice/fluentd/fluent.conf`

```xml
<source>
  @type forward
  bind 0.0.0.0
  port 24224
</source>

<match **>
  @type stdout
</match>
```

The forward input receives logs from Docker, and the stdout output writes the collected logs to the Fluentd container console.

The configuration file is mounted as read-only inside the Fluentd container.

## 4. Design Decisions

The Sidecar pattern was selected to separate logging infrastructure from application business logic.

The application does not need to communicate directly with an external logging system. Instead, Docker handles log forwarding.

This provides the following benefits:

- Separation of concerns.
- Reduced coupling between the application and logging infrastructure.
- Independent configuration of log collection.
- Consistent log forwarding across containerized services.
- Improved maintainability and observability.

Fluentd was selected because it supports configurable log collection, processing and forwarding.

## 5. Running the Solution

Run the following commands from the repository root using PowerShell.

Start and unseal Vault, configure the application token and generate the JWT signing key according to `docs/security.md`.

Start the Message Microservice and its dependencies:

```powershell
docker compose -f .\apps\message-microservice\docker-compose.yml up -d --build
```

Verify the container status:

```powershell
docker compose -f .\apps\message-microservice\docker-compose.yml ps
```

The following services should be running:

- rabbitmq
- fluentd
- message-service

## 6. Verification

Generate application logs by requesting the message collection:

```powershell
Invoke-RestMethod -Uri "http://localhost:8080/api/messages" -Method Get
```

Inspect the logs collected by Fluentd:

```powershell
docker compose -f .\apps\message-microservice\docker-compose.yml logs --tail=50 fluentd
```

Expected evidence includes the configured tag:

```text
bizcord.message-service
```

The collected output should also contain the application log message:

```text
Fetching all messages.
```

This demonstrates that application logs are forwarded from the Message Microservice container to Fluentd.

To monitor incoming logs continuously:

```powershell
docker compose -f .\apps\message-microservice\docker-compose.yml logs -f fluentd
```

## 7. Limitations and Trade-offs

The current implementation collects logs from the Message Microservice and writes them to the Fluentd console.

It does not implement a persistent centralized log storage system, search interface or monitoring dashboard.

Asynchronous forwarding reduces coupling during startup, but log delivery is not guaranteed under all failure conditions.

The Fluentd image currently uses the latest tag. Pinning a specific image version would improve deployment reproducibility.

A production deployment could extend this implementation with:

- Persistent log storage.
- Log retention policies.
- Secure log transport.
- Centralized log search and dashboards.
- Monitoring and alerting.

## 8. Conclusion

The implementation demonstrates the Sidecar pattern by separating log collection from application business logic.

Fluentd receives application logs through the Docker logging driver, providing an extensible logging architecture without introducing a direct Fluentd dependency into the application.


# Potential Failure Points — Message Microservice

## Overview

This document identifies potential failure points in the Bizcord Message Microservice, evaluates their impact, and describes the current mitigation mechanisms and remaining risks.

The analysis focuses on asynchronous messaging, data consistency, request retries, data persistence, and concurrent access to shared resources.

## 1. RabbitMQ Connection or Publishing Failure

### Location

`Messaging/EasyNetQMessageClient.cs`

Method: `PublishAsync<T>()`

### Failure Scenario

RabbitMQ may become temporarily unavailable due to a network interruption, broker restart, connection failure, or communication timeout.

When this occurs, publishing a `MessagePostedEvent` or another application message may fail.

### Impact

- Delayed event delivery.
- Failed message creation requests.
- Other services may not receive expected events.
- Asynchronous business workflows may be interrupted.

### Current Mitigation

The message client implements Polly retry and timeout policies.

The retry policy handles selected connection failures, I/O exceptions, and timeout exceptions.

Failed publishing operations are retried up to three times with exponential delays:

- First retry: 2 seconds.
- Second retry: 4 seconds.
- Third retry: 8 seconds.

Each publishing attempt has a five-second optimistic timeout.

The cancellation token provided by the timeout policy is passed to EasyNetQ.

The retry policy wraps the timeout policy so that each publishing attempt receives its own timeout.

These mechanisms improve resilience against temporary messaging failures.

### Remaining Risk

If all publishing attempts fail, the exception is propagated to the calling application component.

The timeout relies on cooperative cancellation by the underlying operation.

There is no application-level mechanism to persist and automatically resend failed events after the retry policy has been exhausted.

A prolonged RabbitMQ outage can therefore still interrupt application operations.

## 2. Message Saved but Event Not Published

### Location

`Application/Services/MessageService.cs`

Method: `CreateAsync()`

### Failure Scenario

The message is added to the repository before its associated event is published to RabbitMQ.

If publishing fails after the message has been stored, the message remains in the repository without guaranteed event delivery.

### Impact

- Inconsistent state between the Messaging Service and event consumers.
- Missing notifications or other event-driven operations.
- A failed HTTP request may leave a stored message behind.
- Other services may remain unaware of the created message.

### Current Mitigation

The publishing operation is protected by the retry and timeout policies implemented in `EasyNetQMessageClient`.

The retry policy wraps only the publishing operation rather than the entire message creation process.

This avoids repeating the repository insertion during an individual publishing retry.

Application logs record message storage and successful event publication, improving the visibility of publishing failures.

### Remaining Risk

Message persistence and event publishing are separate operations and are not atomic.

If all publishing attempts fail, the stored message remains without guaranteed event delivery.

The current implementation does not provide a Transactional Outbox or another durable mechanism for recovering unpublished events.

A persistent repository combined with a Transactional Outbox could improve consistency between stored messages and published events.

## 3. Duplicate Messages After Request Retries

### Location

`Application/Services/MessageService.cs`

Method: `CreateAsync()`

### Failure Scenario

A message may be stored successfully even though the client does not receive a successful response.

This can occur when publishing fails after storage, a network interruption occurs, or the HTTP response is lost.

The client may subsequently retry the original request.

Each call to `CreateAsync()` creates a new message with a new identifier.

### Impact

- Duplicate messages in a channel.
- Duplicate message events.
- Repeated processing by downstream services.
- Inconsistent notification or activity counts.

### Current Mitigation

The Polly retry policy is limited to the message publishing operation.

It does not repeat the entire `MessageService.CreateAsync()` method.

Consequently, an internal publishing retry does not directly repeat the repository insertion.

### Remaining Risk

The standard REST message creation endpoint does not implement request-level idempotency.

Repeated client requests can therefore create separate messages containing identical content.

Publishing retries may also cause duplicate event delivery when the outcome of a previous publishing attempt is uncertain.

The standard message subscriber does not implement durable event deduplication.

Potential improvements include:

- Client-provided idempotency keys.
- Persistent request deduplication.
- Unique constraints in a persistent database.
- Consumer-side event deduplication.

## 4. Data Loss After a Service Restart

### Location

`Infrastructure/Repositories/MessageRepository.cs`

Field: `_messages`

### Failure Scenario

Messages are stored in an in-memory `List<Message>`.

If the application process crashes, restarts, or is replaced, the stored messages are lost.

### Impact

- Loss of previously created messages.
- Inability to retrieve historical messages.
- Inconsistent state between the Messaging Service and other event consumers.
- Loss of application data during container replacement.

### Current Mitigation

The application accesses message storage through the `IMessageRepository` abstraction.

This separates the business logic from the concrete storage implementation.

The repository abstraction allows a persistent storage implementation to be introduced without requiring substantial changes to the application service or presentation layers.

However, this abstraction does not prevent data loss in the current in-memory implementation.

### Remaining Risk

The current Message Repository does not use a persistent database.

Application restarts result in the loss of stored messages.

The JSON-based Saga State Repository persists workflow state separately, but it does not provide persistent storage for ordinary messages.

Introducing a persistent database and an appropriate backup strategy would reduce the risk of application data loss.

## 5. Concurrent Access to Shared In-Memory Storage

### Location

`Infrastructure/Repositories/MessageRepository.cs`

Relevant methods:

- `Add()`
- `Delete()`
- `GetAll()`
- `GetById()`

Repository registration:

`Program.cs`

### Failure Scenario

The Message Repository is registered as a singleton through dependency injection.

Multiple requests and background operations can therefore access the same in-memory message collection concurrently.

The underlying `List<Message>` is not protected against concurrent reads and writes.

The `GetAll()` method returns the underlying collection, which may be modified while another operation is enumerating it.

### Impact

- Exceptions during collection enumeration.
- Inconsistent query results.
- Concurrent modification of shared message objects.
- Unpredictable behavior when multiple operations execute simultaneously.

### Current Mitigation

The repository abstraction centralizes message storage operations.

However, the current Message Repository does not implement explicit synchronization or thread-safe collection access.

The Saga handlers use synchronization mechanisms for their own internal state, but these mechanisms do not provide global synchronization for the shared Message Repository.

### Remaining Risk

Concurrent access to the Message Repository remains an unresolved reliability risk.

Potential improvements include:

- Synchronization around repository operations.
- Thread-safe collection implementations.
- Returning collection snapshots instead of the underlying mutable collection.
- Persistent database storage with appropriate transaction and concurrency controls.

## 6. Failure Analysis Summary

| Failure Point | Current Mitigation | Remaining Risk |
|---|---|---|
| RabbitMQ connection or publishing failure | Polly retry and timeout policies | Publishing may fail after retries are exhausted |
| Message saved but event not published | Publishing retries and application logging | Non-atomic storage and event publication |
| Duplicate messages after request retries | Retries restricted to the publishing operation | No request-level idempotency or durable consumer deduplication |
| Data loss after a service restart | Repository abstraction | In-memory message data remains non-persistent |
| Concurrent access to shared storage | Centralized repository abstraction | No explicit synchronization in the Message Repository |

## 7. Design Decisions and Trade-offs

Reliability mechanisms are implemented at the messaging infrastructure boundary rather than around the complete business operation.

This design reduces the risk of repeating message creation during publishing retries and keeps communication-related failure handling separate from the application service.

Exponential retry delays reduce the frequency of repeated requests to an unavailable message broker.

Per-attempt timeouts limit the waiting period when the underlying publishing operation responds to cancellation.

The current implementation prioritizes bounded retries, visibility of failures, and separation of responsibilities.

It does not guarantee exactly-once message delivery, atomic event publication, durable message persistence, or complete concurrency safety.

These remaining risks must be considered when extending the system for production use.

## 8. Related Documentation

- [Reliability Measures](reliability-measures.md)
- [Analysis and Design](analysis-and-design.md)
- [Saga Workflow](saga-workflow.md)
- [Logging Sidecar](logging-sidecar.md)
- [Repository README](../README.md)

The reliability measures document describes the implemented policies and the observed behavior during normal operation, RabbitMQ failure, and service recovery.

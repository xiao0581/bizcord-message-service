
# Bizcord – Analysis and Design

## 1. Project Overview

Bizcord is a Discord-like communication platform designed using a microservice architecture.

The system is divided into independent services, each responsible for a specific business domain.

The architecture aims to reduce coupling between components, establish clear service boundaries, and support independent development, deployment, and maintenance.

This repository focuses on the implementation of the Messaging Microservice and its supporting integration components.

## 2. Domains and Microservice Responsibilities

The overall Bizcord architecture consists of the following planned services:

| Microservice | Responsibility |
|---|---|
| Messaging Service | Sending, storing, retrieving, editing, and deleting messages |
| Channel Service | Managing channels, memberships, and permissions |
| User Profile Service | Managing user profiles and settings |
| Authentication Service | Managing authentication and authorization |
| Voice Service | Managing voice communication |
| Video Service | Managing video communication |
| Engagement Service | Managing notifications, reactions, and other engagement features |

Each service has its own business responsibilities and service boundaries.

The Messaging Microservice is the primary implementation in this repository. The other services represent the broader Bizcord architecture and are not independently implemented within this repository.

## 3. Service Boundaries

The Messaging Service is responsible for managing the lifecycle of chat messages.

Its primary responsibilities include:

- Creating and storing messages.
- Retrieving existing messages.
- Updating message content.
- Deleting messages.
- Publishing message-related events.
- Coordinating file attachment workflows.
- Providing REST and GraphQL interfaces for message access.

The Messaging Service does not own user profiles, authentication credentials, channel memberships, channel permissions, or notifications.

These responsibilities belong to their respective business domains.

The service validates JWT credentials for protected internal operations without assuming responsibility for managing user accounts or authentication credentials.

The File Upload Saga uses simulated service handlers to represent file storage, storage quota, message creation, and channel activity responsibilities.

These handlers communicate asynchronously through RabbitMQ but are currently hosted within the Messaging Microservice application.

This separation of responsibilities reduces coupling and establishes boundaries that support independent service deployment in a broader implementation.

## 4. Data Ownership

Each microservice owns the data associated with its business domain.

| Microservice | Owned Data |
|---|---|
| Messaging Service | Message identifiers, sender identifiers, channel identifiers, message content, and creation timestamps |
| Channel Service | Channels, memberships, and channel permissions |
| User Profile Service | User profiles and settings |
| Authentication Service | Authentication credentials and related security data |
| Engagement Service | Notifications and reactions |
| Voice Service | Voice session information |
| Video Service | Video session information |

The Messaging Service references users and channels through their identifiers rather than maintaining ownership of user profiles or channel membership data.

Other services should access domain information through defined APIs or message contracts rather than directly accessing another service's internal data storage.

### Message Entity

The Message entity contains the following properties:

| Property | Type | Description |
|---|---|---|
| Id | Guid | Unique message identifier |
| ChannelId | Guid | Identifier of the associated channel |
| SenderId | Guid | Identifier of the message sender |
| Content | String | Message content |
| CreatedAt | DateTime | Message creation timestamp |

The current implementation stores messages in an in-memory repository.

The repository abstraction separates the application logic from the storage implementation, allowing a persistent storage mechanism to be introduced without requiring changes to the presentation layer.

The Saga Orchestrator maintains separate workflow state through a JSON-based Saga State Repository.

## 5. Inter-service Communication

The architecture supports both synchronous and asynchronous communication.

### Synchronous Communication

Synchronous communication is used when a client requires an immediate response from a service.

The Messaging Microservice exposes REST endpoints for managing messages.

| Method | Endpoint | Responsibility |
|---|---|---|
| GET | /api/messages | Retrieve all messages |
| GET | /api/messages/{id} | Retrieve a specific message |
| POST | /api/messages | Create a message |
| PUT | /api/messages/{id} | Update a message |
| DELETE | /api/messages/{id} | Delete a message |

The API Gateway provides a centralized entry point for configured routes.

It forwards authorized requests to the Messaging Microservice and applies JWT-based authentication and authorization.

The current Gateway configuration exposes message retrieval, message creation, and protected internal publishing operations.

The Messaging Microservice also provides a GraphQL presentation layer at `/graphql`.

GraphQL allows clients to request selected message fields while reusing the existing application service and repository.

The current GraphQL implementation supports read operations.

### Asynchronous Communication

Asynchronous communication is implemented using RabbitMQ and EasyNetQ.

When a message is created, the Messaging Service publishes a `MessagePostedEvent`.

Other services can subscribe to this event without requiring the Messaging Service to call them directly.

For example, the Engagement Service could subscribe to message events and use them to trigger notifications.

The current implementation includes a message subscriber that receives and logs published message events.

Shared message contracts are defined in the `SharedModels` project.

This approach reduces direct dependencies between services and allows event producers and consumers to evolve independently, provided that compatible message contracts are maintained.

### Communication Design Decisions

Synchronous communication is suitable for operations that require an immediate result, such as retrieving or creating a message through an API.

Asynchronous communication is suitable for event distribution and multi-step workflows that do not require all participating operations to complete within the original HTTP request.

The File Upload Saga uses asynchronous commands and events to coordinate workflow steps and compensating operations.

The combination of synchronous APIs and asynchronous messaging supports both immediate client interactions and loosely coupled service communication.

## 6. Messaging Service Design

The Messaging Microservice follows a layered architecture that separates presentation, business logic, domain models, infrastructure, and messaging responsibilities.

| Component | Responsibility |
|---|---|
| Controllers | Handle REST requests and return HTTP responses |
| Application Services | Implement message management and coordinate business operations |
| Domain Entities | Represent message data and domain behavior |
| Repository Interfaces | Define data access contracts |
| Infrastructure | Implement message storage and Saga state persistence |
| Messaging | Publish and subscribe to messages through RabbitMQ |
| SharedModels | Define shared events and Saga message contracts |
| Sagas | Coordinate multi-step workflows and compensating operations |
| GraphQL | Provide an alternative presentation layer |

### Dependency Management

Dependency injection is used to provide application services, repository implementations, and messaging components.

The application service depends on defined interfaces rather than directly depending on concrete infrastructure implementations.

For example, message storage is accessed through a repository abstraction, while asynchronous messaging is accessed through `IMessageClient`.

This separation improves maintainability and allows infrastructure dependencies to be replaced during automated testing.

### Integration Components

The Messaging Microservice is supported by the following integration components:

| Component | Architectural Responsibility |
|---|---|
| API Gateway | Request routing, authentication, and authorization |
| RabbitMQ | Asynchronous message transport |
| Polly | Retry and timeout policies for message publishing |
| HashiCorp Vault | Centralized management of sensitive configuration |
| Fluentd | Application log collection |
| Saga Orchestrator | Workflow coordination and compensation |
| GraphQL | Flexible message retrieval |

These components address separate architectural concerns without requiring all responsibilities to be implemented within the core message management logic.

### Deployment and Independence

The Messaging Microservice and API Gateway are deployed as separate containerized applications.

RabbitMQ, Vault, and Fluentd run as supporting containers.

The Messaging Microservice does not directly access the internal data storage of other business domains.

The current implementation uses in-memory message storage, local JSON-based Saga state persistence, and simulated Saga business handlers.

These implementation choices support local integration and verification while retaining clear separation between business responsibilities.

Independent deployment of the simulated business services and the introduction of durable storage would be required for a more complete distributed implementation.

## 7. Architecture Diagram

The following diagram illustrates the planned Bizcord microservices, their responsibilities, service boundaries, and interactions.

![Bizcord Architecture](Bizcord%20Microservices%20Architecture.png)

The diagram represents the broader Bizcord architecture rather than the exact set of services deployed by this repository.

The current implementation focuses on the Messaging Microservice, API Gateway, and supporting integration components.

Detailed implementation decisions, configuration instructions, verification procedures, and limitations are available in the following documents:

- [API Gateway](api-gateway.md)
- [Failure Points](failure-points.md)
- [Reliability Measures](reliability-measures.md)
- [Security and Vault](security.md)
- [Saga Workflow](saga-workflow.md)
- [Logging Sidecar](logging-sidecar.md)
- [GraphQL Presentation Layer](graphql.md)
- [Repository README](../README.md)

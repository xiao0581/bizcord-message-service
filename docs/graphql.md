
# W47 – GraphQL Presentation Layer

## 1. Overview

The Bizcord Message Microservice provides a GraphQL presentation layer alongside its existing REST API.

GraphQL allows clients to request specific message fields without requiring additional REST endpoints or changes to the underlying business logic.

The implementation uses Hot Chocolate for ASP.NET Core.

## 2. Architecture

```mermaid
flowchart TD
    A[REST Client] --> B[MessagesController]
    C[GraphQL Client] --> D[MessageQuery]
    B --> E[IMessageService]
    D --> E
    E --> F[MessageService]
    F --> G[IMessageRepository]
    G --> H[In-Memory Message Repository]
```

REST and GraphQL are separate presentation layers that reuse the same application service and repository.

The GraphQL layer does not access the repository directly or duplicate business logic.

## 3. Implementation

The GraphQL query class is located at:

`apps/message-microservice/src/MessageMicroservice/MessageMicroservice/GraphQL/MessageQuery.cs`

The implementation provides two query operations:

| Query | Description |
|---|---|
| messages | Retrieves all messages |
| message(id) | Retrieves a single message by its identifier |

Both query operations use IMessageService to retrieve data.

### GraphQL Registration

GraphQL is registered in Program.cs:

```csharp
builder.Services
    .AddGraphQLServer()
    .AddQueryType<MessageQuery>();
```

The GraphQL endpoint is exposed using:

```csharp
app.MapGraphQL();
```

The existing REST endpoints remain available.

## 4. Design Decisions

GraphQL was selected to provide a flexible read interface without changing the existing application architecture.

Clients can select the fields required for a particular view instead of receiving every available field.

The GraphQL query class delegates operations to IMessageService, maintaining separation between the presentation layer and business logic.

The main benefits are:

- Flexible data selection.
- Reduced over-fetching.
- Reuse of existing application services.
- Separation of presentation and business logic.
- Compatibility with the existing REST API.

REST remains available for existing clients and write operations.

## 5. Running the Solution

Run the following commands from the repository root using PowerShell.

Start and unseal Vault, configure the application token and generate the JWT signing key according to `docs/security.md`.

Start the Message Microservice and its dependencies:

```powershell
docker compose -f .\apps\message-microservice\docker-compose.yml up -d --build
```

The GraphQL endpoint is available at:

http://localhost:8080/graphql

The existing REST endpoint is available at:

http://localhost:8080/api/messages

## 6. Verification

### Create a Test Message

Create a message through the existing REST API:

```powershell
$body = @{
    channelId = "22222222-2222-4222-8222-222222222222"
    authorId = "44444444-4444-4444-8444-444444444444"
    content = "GraphQL verification message"
} | ConvertTo-Json

$message = Invoke-RestMethod `
    -Uri "http://localhost:8080/api/messages" `
    -Method Post `
    -ContentType "application/json" `
    -Body $body

$messageId = $message.id
```

The REST API should return the created message.

### Query All Messages

Open the GraphQL endpoint and execute:

```graphql
query {
  messages {
    id
    content
    senderId
    channelId
    createdAt
  }
}
```

The response should include the previously created message.

### Query Selected Fields

Execute:

```graphql
query {
  messages {
    id
    content
  }
}
```

Expected response structure:

```json
{
  "data": {
    "messages": [
      {
        "id": "<message-id>",
        "content": "GraphQL verification message"
      }
    ]
  }
}
```

Only the requested fields should appear in the response.

### Query a Single Message

Execute the following PowerShell commands in the same session used to create the test message:

```powershell
$query = @{
    query = "query { message(id: `"$messageId`") { id content } }"
} | ConvertTo-Json

$result = Invoke-RestMethod `
    -Uri "http://localhost:8080/graphql" `
    -Method Post `
    -ContentType "application/json" `
    -Body $query

$result | ConvertTo-Json -Depth 10
```

The response should contain the message matching the supplied identifier.

### Compare REST and GraphQL

The REST endpoint returns the complete message representation.

GraphQL allows the client to retrieve only the requested fields.

Both interfaces retrieve data through the same application service.

## 7. Limitations and Trade-offs

The current GraphQL implementation supports read operations only.

Message creation, updates and deletion remain available through the REST API.

The GraphQL endpoint is exposed directly by the Message Microservice and is not currently routed through the API Gateway.

The current implementation does not enforce dedicated GraphQL authorization policies.

The message repository stores data in memory, meaning that messages are not preserved after an application restart.

Field selection reduces the amount of data returned to clients but does not necessarily reduce the amount of data retrieved internally by the application service.

A production implementation could introduce:

- GraphQL authorization policies.
- Pagination.
- Query complexity limits.
- Filtering and sorting.
- Persistent data storage.
- API Gateway integration.

## 8. Conclusion

The GraphQL implementation demonstrates how an alternative presentation layer can be introduced without duplicating business logic or replacing the existing REST API.

Both interfaces reuse the same application service, supporting maintainability, flexible data access and separation of concerns.

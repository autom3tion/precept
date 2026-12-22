# Not yet built

This page lists what Precept does not do yet, so you can tell a gap from something you have not found.
Nothing here has a date.

- **Broker transports.** `Precept.Grpc` covers gRPC. Kafka, RabbitMQ and Azure Service Bus would
  land as a `Precept.Messaging` package on the same `Precept.Containers` foundation.
- **Assertions over gRPC and the database.** [Assertions](assertions.md#assertions) cover values,
  the page and HTTP responses. `Precept.Grpc` and `Precept.Data` still carry older helpers that throw
  on their own, such as `Rpc.ShouldFailAsync`, `Status.ShouldHaveDetailContaining` and
  `Db.ShouldReturnRowCountAsync`. They are the next two modules to move onto `Subject<T>`.

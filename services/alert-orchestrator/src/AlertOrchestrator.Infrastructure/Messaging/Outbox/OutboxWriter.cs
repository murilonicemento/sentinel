using System.Diagnostics;
using System.Text.Json;
using AlertOrchestrator.Infrastructure.Persistence;

namespace AlertOrchestrator.Infrastructure.Messaging.Outbox;

/// <summary>
/// Stages a message in the scope's <see cref="AlertOrchestratorDbContext"/>. Nothing is written until the next
/// <c>SaveChanges</c> of that context, which is the repository's save of the alert window: the window and its messages
/// commit together or not at all.
/// </summary>
public sealed class OutboxWriter
{
    private readonly AlertOrchestratorDbContext _context;

    public OutboxWriter(AlertOrchestratorDbContext context)
    {
        _context = context;
    }

    public void Stage<T>(string topic, string key, T payload) where T : class
    {
        _context.OutboxMessages.Add(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            Topic = topic,
            Key = key,
            // Same serialization as the direct Kafka publishers, so consumers see the same JSON.
            Payload = JsonSerializer.Serialize(payload),
            TraceParent = Activity.Current?.IdFormat == ActivityIdFormat.W3C ? Activity.Current.Id : null,
            CreatedAt = DateTime.UtcNow
        });
    }
}

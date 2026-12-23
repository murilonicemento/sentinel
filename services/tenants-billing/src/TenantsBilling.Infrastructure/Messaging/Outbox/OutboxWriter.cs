using System.Diagnostics;
using TenantsBilling.Infrastructure.Persistence;

namespace TenantsBilling.Infrastructure.Messaging.Outbox;

/// <summary>
/// Stages a message in the scope's <see cref="TenantsBillingDbContext"/>. It is written by the next
/// <c>SaveChanges</c>, inside the transaction of <see cref="EfUnitOfWork"/>.
/// </summary>
public sealed class OutboxWriter
{
    private readonly TenantsBillingDbContext _context;

    public OutboxWriter(TenantsBillingDbContext context)
    {
        _context = context;
    }

    public void Stage(string topic, string? key, string payload)
    {
        _context.OutboxMessages.Add(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            Topic = topic,
            Key = key,
            Payload = payload,
            TraceParent = Activity.Current?.IdFormat == ActivityIdFormat.W3C ? Activity.Current.Id : null,
            CreatedAt = DateTime.UtcNow
        });
    }
}

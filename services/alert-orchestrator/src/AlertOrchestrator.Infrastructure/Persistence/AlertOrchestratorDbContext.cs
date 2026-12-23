using AlertOrchestrator.Domain.Aggregates;
using AlertOrchestrator.Infrastructure.Messaging.Outbox;
using AlertOrchestrator.Infrastructure.Persistence.EntityConfigurations;
using Microsoft.EntityFrameworkCore;

namespace AlertOrchestrator.Infrastructure.Persistence;

public sealed class AlertOrchestratorDbContext : DbContext
{
    public AlertOrchestratorDbContext(DbContextOptions<AlertOrchestratorDbContext> options) : base(options)
    {
    }

    public DbSet<AlertWindow> AlertWindows => Set<AlertWindow>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new AlertWindowConfiguration());
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
    }
}
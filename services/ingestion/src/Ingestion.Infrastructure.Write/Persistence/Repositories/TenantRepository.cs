using Dapper;
using Ingestion.Domain.AggregateRoots;
using Ingestion.Domain.Interfaces.Repositories;
using Ingestion.Infrastructure.Write.Persistence.DbContext;

namespace Ingestion.Infrastructure.Write.Persistence.Repositories;

public class TenantRepository : ITenantRepository
{
    private readonly WriteDbContext _writeDbContext;

    public TenantRepository(WriteDbContext writeDbContext)
    {
        _writeDbContext = writeDbContext;
    }

    public async Task<bool> ExistsAsync(Guid tenantId)
    {
        var query = @"SELECT 1 FROM tenant WHERE id = @TenantId AND is_active = true";
        var result =
            await _writeDbContext.Connection.QueryFirstOrDefaultAsync<int?>(query, new { TenantId = tenantId },
                _writeDbContext.Transaction);
        return result.HasValue;
    }

    public async Task<Tenant?> GetByIdAsync(Guid tenantId)
    {
        var query = @"SELECT id, name, is_active, created_at 
                          FROM tenant 
                          WHERE id = @TenantId AND is_active = true";

        return await _writeDbContext.Connection.QueryFirstOrDefaultAsync<Tenant>(query, new { TenantId = tenantId },
            _writeDbContext.Transaction);
    }

    public async Task<bool> EnsureRegisteredAsync(Tenant tenant)
    {
        // Under READ COMMITTED a concurrent insert of the same id makes this one wait and then do nothing, so the
        // SELECT reads the row the other registration committed.
        const string insert = @"INSERT INTO tenant (id, name, is_active, created_at)
                                VALUES (@Id, @Name, @IsActive, @CreatedAt)
                                ON CONFLICT (id) DO NOTHING";
        const string select = "SELECT is_active FROM tenant WHERE id = @Id";

        await _writeDbContext.Connection.ExecuteAsync(insert, tenant, _writeDbContext.Transaction);
        return await _writeDbContext.Connection.QuerySingleAsync<bool>(select, new { tenant.Id },
            _writeDbContext.Transaction);
    }
}
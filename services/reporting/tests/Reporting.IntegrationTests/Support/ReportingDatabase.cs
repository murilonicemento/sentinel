using Npgsql;
using Testcontainers.PostgreSql;

namespace Reporting.IntegrationTests.Support;

/// <summary>
/// A PostgreSQL 15.5 with the <c>reporting</c> section of the real <c>platform/init-db/postgres/2-schema.sql</c>, so a
/// broken bootstrap script fails here first.
/// </summary>
public sealed class ReportingDatabase : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:15.5").Build();

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        await ApplySchemaAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public async Task ApplySchemaAsync()
    {
        var script = await File.ReadAllLinesAsync(Path.Combine(RepositoryRoot(), "platform", "init-db", "postgres",
            "2-schema.sql"));
        var section = script
            .SkipWhile(line => !line.StartsWith(@"\c reporting"))
            .Skip(1)
            .TakeWhile(line => !line.StartsWith(@"\c "))
            .ToList();
        if (section.Count == 0)
            throw new InvalidOperationException("2-schema.sql has no reporting section.");

        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(string.Join('\n', section), connection);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<long> CountAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Sentinel.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Sentinel.sln not found.");
    }
}

using MySql.Data.MySqlClient;

namespace PubSoft.Core.Tests;

internal sealed class IsolatedMySqlDatabase : IAsyncDisposable
{
    private readonly MySqlConnectionStringBuilder _adminConnectionString;
    private readonly string _schema;

    private IsolatedMySqlDatabase(string schema, MySqlConnectionStringBuilder adminConnectionString)
    {
        _schema = schema;
        _adminConnectionString = adminConnectionString;
        var testConnectionString = new MySqlConnectionStringBuilder(adminConnectionString.ConnectionString)
        {
            Database = schema
        };
        ConnectionString = testConnectionString.ConnectionString;
    }

    public string ConnectionString { get; }

    public static async Task<IsolatedMySqlDatabase> CreateAsync()
    {
        var configuredConnectionString = Environment.GetEnvironmentVariable("PUBSOFT_MYSQL");
        if (string.IsNullOrWhiteSpace(configuredConnectionString))
            throw new InvalidOperationException("PUBSOFT_MYSQL is required.");

        var adminConnectionString = new MySqlConnectionStringBuilder(configuredConnectionString)
        {
            Database = string.Empty
        };
        var schema = $"pubsoft_it_{Guid.NewGuid():N}";
        await using var connection = new MySqlConnection(adminConnectionString.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE DATABASE `{schema}` CHARACTER SET utf8mb4";
        await command.ExecuteNonQueryAsync();
        return new IsolatedMySqlDatabase(schema, adminConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        await using var connection = new MySqlConnection(_adminConnectionString.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP DATABASE IF EXISTS `{_schema}`";
        await command.ExecuteNonQueryAsync();
    }
}

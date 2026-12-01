using System.Data;
using Profitics.Application.Common.Interfaces;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace Profitics.Infrastructure.Analytics;

/// <summary>
/// Creates MS SQL Server database connections for Dapper analytical queries.
/// </summary>
public sealed class DapperSqlConnectionFactory : ISqlConnectionFactory
{
    private readonly string _connectionString;

    public DapperSqlConnectionFactory(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");
        }

        _connectionString = connectionString;
    }

    public IDbConnection CreateConnection() => new SqlConnection(_connectionString);
}

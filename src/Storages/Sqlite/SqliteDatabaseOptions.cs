using Microsoft.Data.Sqlite;

namespace Kumo.Storage.Sqlite;

/// <summary>A file (connection string) or an in-memory database (one connection kept open).</summary>
internal sealed class SqliteDatabaseOptions : IDisposable
{
	private SqliteDatabaseOptions(string? connectionString, SqliteConnection? connection)
	{
		ConnectionString = connectionString;
		Connection = connection;
	}

	/// <summary>For a file; <c>null</c> in memory.</summary>
	public string? ConnectionString { get; }

	/// <summary>An in-memory database exists while this connection is open, so all contexts share it.</summary>
	public SqliteConnection? Connection { get; }

	public static SqliteDatabaseOptions FromConnectionString(string connectionString)
	{
		var builder = new SqliteConnectionStringBuilder(connectionString);
		if (builder.DataSource != ":memory:" && builder.Mode != SqliteOpenMode.Memory)
			return new SqliteDatabaseOptions(builder.ToString(), null);

		var connection = new SqliteConnection(builder.ToString());
		connection.Open();
		return new SqliteDatabaseOptions(null, connection);
	}

	public void Dispose() => Connection?.Dispose();
}

using Microsoft.Data.Sqlite;

namespace Kumo.Storage.Sqlite;

internal sealed class SqliteDatabaseOptions : IDisposable
{
	private SqliteDatabaseOptions(string? connectionString, SqliteConnection? connection)
	{
		ConnectionString = connectionString;
		Connection = connection;
	}

	public string? ConnectionString { get; }

	/// <summary>An in-memory database lives while this connection is open.</summary>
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

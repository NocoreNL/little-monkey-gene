using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

namespace LittleMonkeyGene.Testing;

/// <summary>
/// A fresh, empty database for one fixture on the provider <see cref="TestProviders.Current"/> names: an in-memory SQLite database, or a
/// uniquely named database on the test server, dropped by force on disposal.
/// </summary>
public sealed class TestDatabase : IDisposable, IAsyncDisposable
{
    private const int SqlServerExclusiveLockOnModel = 1807;

    private const int CreateAttempts = 5;

    private readonly string? _serverConnectionString;

    private readonly string _name;

    private DbConnection? _connection;

    private bool _disposed;

    private TestDatabase(TestProvider provider, string connectionString, string? serverConnectionString, string name)
    {
        Provider = provider;
        ConnectionString = connectionString;
        _serverConnectionString = serverConnectionString;
        _name = name;
    }

    /// <summary>Gets the provider the database lives on.</summary>
    public TestProvider Provider { get; }

    /// <summary>Gets the connection string to the database; unpooled on the servers.</summary>
    public string ConnectionString { get; }

    /// <summary>
    /// Gets a connection to the database, opened on first access (SQLite: at creation, as it keeps the in-memory database alive).
    /// </summary>
    public DbConnection Connection
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_connection is null)
            {
                _connection = Provider == TestProvider.SqlServer
                    ? new SqlConnection(ConnectionString)
                    : new NpgsqlConnection(ConnectionString);
                _connection.Open();
            }

            return _connection;
        }
    }

    /// <summary>Creates a fresh database on the current provider.</summary>
    /// <returns>The database.</returns>
    public static TestDatabase Create() => Task.Run(() => CreateAsync()).GetAwaiter().GetResult();

    /// <summary>Creates a fresh database on the current provider.</summary>
    /// <param name="ct">Cancels the creation.</param>
    /// <returns>The database.</returns>
    public static async Task<TestDatabase> CreateAsync(CancellationToken ct = default)
    {
        var provider = TestProviders.Current;
        if (provider == TestProvider.Sqlite)
        {
            var sqlite = new TestDatabase(provider, $"DataSource=lmg-{Guid.NewGuid()};Mode=Memory;Cache=Shared", null, string.Empty);
            sqlite._connection = new SqliteConnection(sqlite.ConnectionString);
            await sqlite._connection.OpenAsync(ct).ConfigureAwait(false);
            return sqlite;
        }

        var server = ServerConnectionString(provider, await TestServers.ServerConnectionStringAsync(provider, ct).ConfigureAwait(false));
        var name = $"lmg_{Guid.NewGuid():N}";
        await CreateDatabaseAsync(provider, server, name, ct).ConfigureAwait(false);
        string connectionString = provider == TestProvider.SqlServer
            ? new SqlConnectionStringBuilder(server)
            {
                InitialCatalog = name,
                Pooling = false,
                TrustServerCertificate = true,
            }.ConnectionString
            : new NpgsqlConnectionStringBuilder(server) { Database = name, Pooling = false }.ConnectionString;
        return new TestDatabase(provider, connectionString, server, name);
    }

    /// <summary>Configures a context to use this database.</summary>
    /// <typeparam name="TContext">The context type.</typeparam>
    /// <param name="builder">The options builder.</param>
    /// <param name="sharedConnection">Whether to use <see cref="Connection"/> rather than <see cref="ConnectionString"/>.</param>
    /// <param name="executionStrategy">The execution strategy to set, if any.</param>
    /// <param name="keySequences">
    /// Whether integer keys get sequence defaults on SQL Server, so that seeds can insert explicit keys; when false they
    /// stay IDENTITY columns, as most applications have them, and a seed must leave every key to the database.
    /// </param>
    /// <returns>The builder.</returns>
    public DbContextOptionsBuilder<TContext> Use<TContext>(
        DbContextOptionsBuilder<TContext> builder,
        bool sharedConnection = false,
        Func<ExecutionStrategyDependencies, IExecutionStrategy>? executionStrategy = null,
        bool keySequences = true)
        where TContext : DbContext
    {
        Use((DbContextOptionsBuilder)builder, sharedConnection, executionStrategy, keySequences);
        return builder;
    }

    /// <summary>Configures a context to use this database; on SQL Server, integer keys get sequence defaults unless told otherwise.</summary>
    /// <param name="builder">The options builder.</param>
    /// <param name="sharedConnection">Whether to use <see cref="Connection"/> rather than <see cref="ConnectionString"/>.</param>
    /// <param name="executionStrategy">The execution strategy to set, if any.</param>
    /// <param name="keySequences">
    /// Whether integer keys get sequence defaults on SQL Server, so that seeds can insert explicit keys; when false they
    /// stay IDENTITY columns, as most applications have them, and a seed must leave every key to the database.
    /// </param>
    /// <returns>The builder.</returns>
    public DbContextOptionsBuilder Use(
        DbContextOptionsBuilder builder,
        bool sharedConnection = false,
        Func<ExecutionStrategyDependencies, IExecutionStrategy>? executionStrategy = null,
        bool keySequences = true)
    {
        ArgumentNullException.ThrowIfNull(builder);
        switch (Provider)
        {
            case TestProvider.Sqlite:
                Action<SqliteDbContextOptionsBuilder> sqlite = o =>
                {
                    if (executionStrategy is not null)
                    {
                        o.ExecutionStrategy(executionStrategy);
                    }
                };
                _ = sharedConnection ? builder.UseSqlite(Connection, sqlite) : builder.UseSqlite(ConnectionString, sqlite);
                break;
            case TestProvider.SqlServer:
                Action<SqlServerDbContextOptionsBuilder> sqlServer = o =>
                {
                    if (executionStrategy is not null)
                    {
                        o.ExecutionStrategy(executionStrategy);
                    }
                };
                _ = sharedConnection ? builder.UseSqlServer(Connection, sqlServer) : builder.UseSqlServer(ConnectionString, sqlServer);
                if (keySequences)
                {
                    builder.ReplaceService<IModelCustomizer, KeySequenceModelCustomizer>();
                }

                break;
            default:
                Action<NpgsqlDbContextOptionsBuilder> npgsql = o =>
                {
                    if (executionStrategy is not null)
                    {
                        o.ExecutionStrategy(executionStrategy);
                    }
                };
                _ = sharedConnection ? builder.UseNpgsql(Connection, npgsql) : builder.UseNpgsql(ConnectionString, npgsql);
                break;
        }

        return builder;
    }

    /// <summary>
    /// Restarts the key sequence of every table whose single integer key is generated on add at the table's largest key plus one, so
    /// that inserts after a seed with explicit keys get the next key. Does nothing on SQLite, whose keys already follow the largest.
    /// </summary>
    /// <param name="context">A context on this database.</param>
    /// <param name="ct">Cancels the reset.</param>
    /// <returns>A task that completes when the sequences are reset.</returns>
    public async Task ResetKeySequencesAsync(DbContext context, CancellationToken ct = default)
    {
        foreach (var sql in KeySequenceResets(context))
        {
            await context.Database.ExecuteSqlRawAsync(sql, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Restarts the key sequence of every table whose single integer key is generated on add at the table's largest key plus one, so
    /// that inserts after a seed with explicit keys get the next key. Does nothing on SQLite, whose keys already follow the largest.
    /// </summary>
    /// <param name="context">A context on this database.</param>
    public void ResetKeySequences(DbContext context)
    {
        foreach (var sql in KeySequenceResets(context))
        {
            context.Database.ExecuteSqlRaw(sql);
        }
    }

    /// <summary>
    /// Decides whether the key column of an entity type is an IDENTITY column in the database. Only SQL Server is asked;
    /// on the other providers the answer is <see langword="false"/>.
    /// </summary>
    /// <param name="context">A context on this database, whose model maps the entity type.</param>
    /// <param name="entityType">The CLR type of an entity type with a single-column key.</param>
    /// <param name="ct">Cancels the query.</param>
    /// <returns>Whether SQL Server reports the key column as IDENTITY.</returns>
    public async Task<bool> IsIdentityKeyAsync(DbContext context, Type entityType, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(entityType);
        if (Provider != TestProvider.SqlServer)
        {
            return false;
        }

        var type = context.Model.FindEntityType(entityType)
            ?? throw new ArgumentException($"{entityType.Name} is not an entity type of the context.", nameof(entityType));
        var table = StoreObjectIdentifier.Create(type, StoreObjectType.Table)
            ?? throw new ArgumentException($"{entityType.Name} is not mapped to a table.", nameof(entityType));
        var column = type.FindPrimaryKey()!.Properties.Single().GetColumnName(table)!;
        var qualified = QuoteQualified(table.Schema, table.Name);
        var flag = await context.Database
            .SqlQueryRaw<int?>("SELECT COLUMNPROPERTY(OBJECT_ID({0}), {1}, 'IsIdentity') AS [Value]", qualified, column)
            .SingleAsync(ct)
            .ConfigureAwait(false);
        return flag == 1;
    }

    /// <summary>Closes the connection and drops the database by force.</summary>
    public void Dispose() => Task.Run(async () => await DisposeAsync().ConfigureAwait(false)).GetAwaiter().GetResult();

    /// <summary>Closes the connection and drops the database by force.</summary>
    /// <returns>A task that completes when the database is gone.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_connection is not null)
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
        }

        if (_serverConnectionString is null)
        {
            return;
        }

        var sql = Provider == TestProvider.SqlServer
            ? $"ALTER DATABASE {Quote(_name)} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {Quote(_name)};"
            : $"DROP DATABASE {Quote(_name)} WITH (FORCE);";
        await ExecuteOnServerAsync(Provider, _serverConnectionString, sql, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds the connection string the server-level commands (CREATE and DROP DATABASE) use from the server's, as the database's own
    /// is built: on SQL Server it trusts the server certificate, so that a server named by <c>LMG_TEST_SQLSERVER</c> without
    /// <c>TrustServerCertificate</c> works for both. Pooling stays as the server's string has it, since these commands reach the
    /// administrative database, never the one being dropped.
    /// </summary>
    /// <param name="provider">SQL Server or PostgreSQL.</param>
    /// <param name="server">The server's connection string.</param>
    /// <returns>The connection string for server-level commands.</returns>
    internal static string ServerConnectionString(TestProvider provider, string server) => provider == TestProvider.SqlServer
        ? new SqlConnectionStringBuilder(server) { TrustServerCertificate = true }.ConnectionString
        : server;

    // The one place a database comes into being, so that a faster strategy (a template, a snapshot) can replace it.
    private static async Task CreateDatabaseAsync(TestProvider provider, string server, string name, CancellationToken ct)
    {
        var sql = $"CREATE DATABASE {SqlPatterns.Quote(provider, name)}";
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await ExecuteOnServerAsync(provider, server, sql, ct).ConfigureAwait(false);
                return;
            }
            catch (SqlException e) when (e.Number == SqlServerExclusiveLockOnModel && attempt < CreateAttempts)
            {
                // Another CREATE DATABASE holds the model database; wait and try again.
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task ExecuteOnServerAsync(TestProvider provider, string server, string sql, CancellationToken ct)
    {
        DbConnection connection = provider == TestProvider.SqlServer ? new SqlConnection(server) : new NpgsqlConnection(server);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
#pragma warning disable CA2100 // The statement is built from generated database names only.
                command.CommandText = sql;
#pragma warning restore CA2100
                await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }
    }

    private static bool IsGeneratedIntegerKey(IProperty property) =>
        (property.ValueGenerated & ValueGenerated.OnAdd) != 0
        && (Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType) is var type
        && (type == typeof(int) || type == typeof(long) || type == typeof(short));

    private static string Literal(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    // A property configured with its own sequence names it; otherwise UseKeySequences names it after the root entity type plus the model's
    // suffix, in the model's sequence schema. The sequence must be in the model, so that a change in that naming fails here, not silently.
    private static ISequence FindKeySequence(IProperty property, in StoreObjectIdentifier table)
    {
        var model = property.DeclaringType.Model;
        var root = property.DeclaringType is IEntityType entityType ? entityType.GetRootType() : property.DeclaringType;
        var name = SqlServerPropertyExtensions.GetSequenceName(property, table)
            ?? root.ShortName() + SqlServerModelExtensions.GetSequenceNameSuffix(model);
        var schema = SqlServerPropertyExtensions.GetSequenceSchema(property, table) ?? SqlServerModelExtensions.GetSequenceSchema(model);
        return model.FindSequence(name, schema)
            ?? throw new InvalidOperationException($"The key sequence '{schema}.{name}' of {property.DeclaringType.DisplayName()}.{property.Name} is not in the model.");
    }

    private string Quote(string name) => SqlPatterns.Quote(Provider, name);

    private string QuoteQualified(string? schema, string name) => schema is null ? Quote(name) : Quote(schema) + "." + Quote(name);

    private List<string> KeySequenceResets(DbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Provider == TestProvider.Sqlite)
        {
            return [];
        }

        // The design-time model keeps the sequence and value generation annotations that the runtime model may leave out.
        var model = context.GetService<IDesignTimeModel>().Model;
        var keys = new List<(StoreObjectIdentifier Table, IProperty Property)>();
        foreach (var entityType in model.GetEntityTypes())
        {
            var key = entityType.FindPrimaryKey();
            var table = StoreObjectIdentifier.Create(entityType, StoreObjectType.Table);
            if (key is not { Properties.Count: 1 } || table is null || !IsGeneratedIntegerKey(key.Properties[0]))
            {
                continue;
            }

            if (!keys.Exists(k => k.Table == table.Value))
            {
                keys.Add((table.Value, key.Properties[0]));
            }
        }

        return Provider == TestProvider.SqlServer ? SqlServerResets(keys) : PostgreSqlResets(keys);
    }

    private List<string> SqlServerResets(List<(StoreObjectIdentifier Table, IProperty Property)> keys)
    {
        // Tables that share a sequence (TPC) restart it past the largest key of them all.
        var sequences = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (table, property) in keys)
        {
            if (SqlServerPropertyExtensions.GetValueGenerationStrategy(property, table) != SqlServerValueGenerationStrategy.Sequence)
            {
                continue;
            }

            var found = FindKeySequence(property, table);
            var sequence = QuoteQualified(found.Schema, found.Name);
            if (!sequences.TryGetValue(sequence, out var maxima))
            {
                sequences[sequence] = maxima = [];
            }

            maxima.Add($"SELECT MAX({Quote(property.GetColumnName(table)!)}) AS k FROM {QuoteQualified(table.Schema, table.Name)}");
        }

        return sequences
            .Select(s => new StringBuilder()
                .Append(CultureInfo.InvariantCulture, $"DECLARE @next bigint = (SELECT COALESCE(MAX(k), 0) + 1 FROM ({string.Join(" UNION ALL ", s.Value)}) AS m);")
                .Append(CultureInfo.InvariantCulture, $" DECLARE @sql nvarchar(max) = {Literal($"ALTER SEQUENCE {s.Key} RESTART WITH ")} + CAST(@next AS nvarchar(20));")
                .Append(" EXEC (@sql);")
                .ToString())
            .ToList();
    }

    private List<string> PostgreSqlResets(List<(StoreObjectIdentifier Table, IProperty Property)> keys)
    {
        var resets = new List<string>();
        foreach (var (table, property) in keys)
        {
            if (NpgsqlPropertyExtensions.GetValueGenerationStrategy(property, table) is not (NpgsqlValueGenerationStrategy.IdentityByDefaultColumn
                or NpgsqlValueGenerationStrategy.IdentityAlwaysColumn or NpgsqlValueGenerationStrategy.SerialColumn))
            {
                continue;
            }

            var qualified = QuoteQualified(table.Schema, table.Name);
            var column = property.GetColumnName(table)!;
            resets.Add(
                $"SELECT setval(pg_get_serial_sequence({Literal(qualified)}, {Literal(column)}), COALESCE(MAX({Quote(column)}), 0) + 1, false) FROM {qualified}");
        }

        return resets;
    }
}

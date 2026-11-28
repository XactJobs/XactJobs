using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
#if ORACLE
using Oracle.ManagedDataAccess.Client;
#endif
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;
using Testcontainers.Oracle;
using XactJobs.Internal.SqlDialects;
#if MYSQL
using MySql.Data.MySqlClient;
#endif
using Testcontainers.MySql;

namespace XactJobs.Tests.Databases;

/// <summary>
/// One container per database, shared by the tests of its collection, which run one at a time.
/// The schema comes from the scripts in the sql folder, so the migration scripts are tested too.
/// </summary>
public abstract class DatabaseFixture : IAsyncLifetime
{
    private static readonly Lazy<bool> DockerAvailable = new(CheckDockerAvailable);

    public static bool IsDockerAvailable => DockerAvailable.Value;

    /// <summary>
    /// The concrete dialect: the shared interface is internal to the library.
    /// </summary>
    public abstract dynamic Dialect { get; }

    public abstract bool SupportsRetryOnFailure { get; }

    /// <summary>
    /// Returns the number of indexes on the leaser column of the job table.
    /// </summary>
    public abstract string CountLeaserIndexesSql { get; }

    public abstract void Configure(DbContextOptionsBuilder options, bool retryOnFailure);

    protected abstract Task StartContainerAsync();

    protected abstract Task StopContainerAsync();

    protected abstract Task CreateSchemaAsync();

    /// <summary>
    /// Ends every other session on the test database from the server's side, as a restart or a failover of the database does: the
    /// clients' connections fail in the middle of what they're doing, also of a commit.
    /// </summary>
    public abstract Task KillOtherSessionsAsync();

    public async Task InitializeAsync()
    {
        if (IsDockerAvailable)
        {
            await StartContainerAsync();
            await CreateSchemaAsync();
        }
    }

    public async Task DisposeAsync()
    {
        await StopContainerAsync();
    }

    /// <summary>
    /// Gives a test an empty database.
    /// </summary>
    public virtual async Task PrepareForTestAsync()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>();

        Configure(options, retryOnFailure: false);

        await using var db = new TestDbContext(options.Options);

        await db.Jobs.ExecuteDeleteAsync();
        await db.JobHistory.ExecuteDeleteAsync();
        await db.PeriodicJobs.ExecuteDeleteAsync();
    }

    protected static IEnumerable<string> GetMigrationScripts(string databaseName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory != null && !Directory.Exists(Path.Combine(directory.FullName, "sql", "v0.1.0")))
        {
            directory = directory.Parent;
        }

        if (directory == null)
        {
            throw new DirectoryNotFoundException($"Could not find the sql folder above {AppContext.BaseDirectory}");
        }

        return new DirectoryInfo(Path.Combine(directory.FullName, "sql"))
            .GetDirectories("v*")
            .OrderBy(d => Version.Parse(d.Name[1..]))
            .Select(d => Path.Combine(d.FullName, $"xact-jobs-{databaseName}-{d.Name}.sql"))
            .Where(File.Exists);
    }

    protected static async Task ExecuteAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();

        command.CommandText = sql;

        await command.ExecuteNonQueryAsync();
    }

    private static bool CheckDockerAvailable()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("docker", "info")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            });

            if (process == null) return false;

            // the output is not read: discard it so the process can't block on a full pipe
            process.OutputDataReceived += (_, _) => { };
            process.ErrorDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            if (process.WaitForExit(TimeSpan.FromSeconds(15)))
            {
                return process.ExitCode == 0;
            }

            process.Kill();

            return false;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false; // docker is not installed
        }
    }
}

/// <summary>
/// A test that needs a database container. It's skipped if Docker isn't running.
/// </summary>
public sealed class DockerFactAttribute : FactAttribute
{
    public DockerFactAttribute()
    {
        if (!DatabaseFixture.IsDockerAvailable)
        {
            Skip = "Docker is not running";
        }
    }
}

// each provider only where it's referenced (see the project file)
#if MYSQL
public abstract class MySqlFixtureBase : DatabaseFixture
{
    private readonly MySqlContainer _container = new MySqlBuilder("mysql:8.4.13").Build();

    protected string ConnectionString => _container.GetConnectionString();

    public override dynamic Dialect { get; } = new MySqlDialect();

    public override bool SupportsRetryOnFailure => true;

    public override string CountLeaserIndexesSql => "SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema = DATABASE() AND table_name = 'xact_jobs_job' AND column_name = 'leaser'";

    protected override Task StartContainerAsync() => _container.StartAsync();

    protected override Task StopContainerAsync() => _container.DisposeAsync().AsTask();

    public override async Task KillOtherSessionsAsync()
    {
        await using var connection = new MySqlConnection(ConnectionString);

        await connection.OpenAsync();

        var ids = new List<long>();

        await using (var command = connection.CreateCommand())
        {
            // the workers' sessions are of the same user, who can end them
            command.CommandText = "SELECT id FROM information_schema.processlist WHERE db = DATABASE() AND id <> CONNECTION_ID()";

            await using var reader = await command.ExecuteReaderAsync();

            while (await reader.ReadAsync()) ids.Add(Convert.ToInt64(reader.GetValue(0)));
        }

        foreach (var id in ids)
        {
            try
            {
                await ExecuteAsync(connection, $"KILL {id}");
            }
            catch (MySqlException)
            {
                // it ended meanwhile
            }
        }
    }

    protected override async Task CreateSchemaAsync()
    {
        await using var connection = new MySqlConnection(ConnectionString);

        await connection.OpenAsync();

        foreach (var script in GetMigrationScripts("mysql"))
        {
            await ExecuteAsync(connection, await File.ReadAllTextAsync(script));
        }
    }
}

/// <summary>
/// The official provider, MySql.EntityFrameworkCore.
/// </summary>
public sealed class OfficialMySqlFixture : MySqlFixtureBase
{
    public override void Configure(DbContextOptionsBuilder options, bool retryOnFailure)
    {
        options.UseMySQL(ConnectionString, mySql =>
        {
            if (retryOnFailure)
            {
                mySql.EnableRetryOnFailure();
            }
        });
    }
}
#endif

#if POMELO
public sealed class PomeloMySqlFixture : MySqlFixtureBase
{
    public override void Configure(DbContextOptionsBuilder options, bool retryOnFailure)
    {
        options.UseMySql(ConnectionString, new MySqlServerVersion(new Version(8, 0, 36)), mySql =>
        {
            if (retryOnFailure)
            {
                mySql.EnableRetryOnFailure();
            }
        });
    }
}
#endif

public sealed class SqlServerFixture : DatabaseFixture
{
    private const string DatabaseName = "xact_jobs_tests";

    private readonly MsSqlContainer _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-CU27-GDR1-ubuntu-22.04").Build();

    // no idle connection resiliency: SqlClient would reconnect a connection the database ended while it was idle, silently, so
    // KillOtherSessionsAsync would only show when it hit a command, by chance. Without it, a job holding an ended connection fails, as
    // on the other databases
    private string ConnectionString => new SqlConnectionStringBuilder(_container.GetConnectionString())
    {
        InitialCatalog = DatabaseName,
        ConnectRetryCount = 0
    }.ConnectionString;

    public override dynamic Dialect { get; } = new SqlServerDialect();

    public override bool SupportsRetryOnFailure => true;

    public override string CountLeaserIndexesSql => @"
SELECT COUNT(*)
FROM sys.index_columns ic
JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
WHERE ic.object_id = OBJECT_ID('XactJobs.Job') AND c.name = 'Leaser'";

    public override void Configure(DbContextOptionsBuilder options, bool retryOnFailure)
    {
        options.UseSqlServer(ConnectionString, sqlServer =>
        {
            if (retryOnFailure)
            {
                sqlServer.EnableRetryOnFailure();
            }
        });
    }

    protected override Task StartContainerAsync() => _container.StartAsync();

    protected override Task StopContainerAsync() => _container.DisposeAsync().AsTask();

    public override async Task KillOtherSessionsAsync()
    {
        await using var master = new SqlConnection(_container.GetConnectionString());

        await master.OpenAsync();

        await ExecuteAsync(master, $@"
DECLARE @sql nvarchar(max) = N'';
SELECT @sql += N'KILL ' + CAST(session_id AS nvarchar(10)) + N';'
FROM sys.dm_exec_sessions
WHERE database_id = DB_ID('{DatabaseName}') AND session_id <> @@SPID AND is_user_process = 1;
EXEC sp_executesql @sql;");
    }

    protected override async Task CreateSchemaAsync()
    {
        await using (var master = new SqlConnection(_container.GetConnectionString()))
        {
            await master.OpenAsync();

            await ExecuteAsync(master, $"CREATE DATABASE {DatabaseName}");
        }

        await using var connection = new SqlConnection(ConnectionString);

        await connection.OpenAsync();

        foreach (var script in GetMigrationScripts("sqlserver"))
        {
            await ExecuteAsync(connection, await File.ReadAllTextAsync(script));
        }
    }
}

#if ORACLE
public sealed class OracleFixture : DatabaseFixture
{
    private readonly OracleContainer _container = new OracleBuilder("gvenzl/oracle-free:23.26.3-slim")
        .WithDatabase("xact_jobs_tests") // not the default one, which the image would then try to create again
        .Build();

    public override dynamic Dialect { get; } = new OracleDialect();

    public override bool SupportsRetryOnFailure => false;

    public override string CountLeaserIndexesSql => "SELECT COUNT(*) FROM user_ind_columns WHERE table_name = 'XACT_JOBS_JOB' AND column_name = 'LEASER'";

    public override void Configure(DbContextOptionsBuilder options, bool retryOnFailure)
    {
        options.UseOracle(_container.GetConnectionString());
    }

    protected override Task StartContainerAsync() => _container.StartAsync();

    protected override Task StopContainerAsync() => _container.DisposeAsync().AsTask();

    public override async Task KillOtherSessionsAsync()
    {
        var app = new OracleConnectionStringBuilder(_container.GetConnectionString());

        // the image gives SYSTEM the app user's password
        var admin = new OracleConnectionStringBuilder(app.ConnectionString) { UserID = "system" };

        await using var connection = new OracleConnection(admin.ConnectionString);

        await connection.OpenAsync();

        await ExecuteAsync(connection, $@"
BEGIN
  FOR s IN (SELECT sid, serial# AS serial FROM v$session WHERE username = '{app.UserID.ToUpperInvariant()}') LOOP
    BEGIN
      EXECUTE IMMEDIATE 'ALTER SYSTEM KILL SESSION ''' || s.sid || ',' || s.serial || ''' IMMEDIATE';
    EXCEPTION WHEN OTHERS THEN NULL; -- it ended meanwhile
    END;
  END LOOP;
END;");
    }

    protected override async Task CreateSchemaAsync()
    {
        await using var connection = new OracleConnection(_container.GetConnectionString());

        await connection.OpenAsync();

        foreach (var script in GetMigrationScripts("oracle"))
        {
            // Oracle runs one statement at a time
            var statements = (await File.ReadAllTextAsync(script))
                .Split(';')
                .Select(RemoveComments)
                .Where(statement => statement.Length > 0);

            foreach (var statement in statements)
            {
                await ExecuteAsync(connection, statement);
            }
        }
    }

    private static string RemoveComments(string statement)
    {
        var lines = statement
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => !line.StartsWith("--"));

        return string.Join('\n', lines).Trim();
    }
}
#endif

#if MYSQL
[CollectionDefinition(Name)]
public sealed class OfficialMySqlCollection : ICollectionFixture<OfficialMySqlFixture>
{
    public const string Name = "OfficialMySql";
}
#endif

#if POMELO
[CollectionDefinition(Name)]
public sealed class PomeloMySqlCollection : ICollectionFixture<PomeloMySqlFixture>
{
    public const string Name = "PomeloMySql";
}
#endif

[CollectionDefinition(Name)]
public sealed class SqlServerCollection : ICollectionFixture<SqlServerFixture>
{
    public const string Name = "SqlServer";
}

#if ORACLE
[CollectionDefinition(Name)]
public sealed class OracleCollection : ICollectionFixture<OracleFixture>
{
    public const string Name = "Oracle";
}
#endif

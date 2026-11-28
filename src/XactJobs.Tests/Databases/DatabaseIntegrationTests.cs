using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XactJobs.Internal.SqlDialects;
using XactJobs.Tests.Postgres;

namespace XactJobs.Tests.Databases;

[Collection(OfficialMySqlCollection.Name)]
public sealed class OfficialMySqlIntegrationTests(OfficialMySqlFixture fixture) : MySqlIntegrationTests(fixture);

#if !NET10_0_OR_GREATER // Pomelo doesn't support EF Core 10 yet
[Collection(PomeloMySqlCollection.Name)]
public sealed class PomeloMySqlIntegrationTests(PomeloMySqlFixture fixture) : MySqlIntegrationTests(fixture);
#endif

public abstract class MySqlIntegrationTests(MySqlFixtureBase fixture) : DatabaseIntegrationTests(fixture)
{
    /// <summary>
    /// For the EF migrations route: the database decides if the schema from the model is valid.
    /// The tables are renamed, because the database already has the ones from the SQL scripts.
    /// </summary>
    [DockerFact]
    public async Task SchemaGeneratedFromTheModel_IsAcceptedByTheDatabase()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>();

        fixture.Configure(options, retryOnFailure: false);

        await using var db = new TestDbContext(options.Options);

        var script = db.Database.GenerateCreateScript().Replace("xact_jobs_", "model_check_");

        Assert.Contains("model_check_job", script);

        try
        {
            await db.Database.ExecuteSqlRawAsync(script);

            await db.Database.ExecuteSqlRawAsync("INSERT INTO model_check_job (scheduled_at, queue, type_name, method_name, method_args, error_count) VALUES (UTC_TIMESTAMP(6), 'q', 'T', 'M', '[]', 0)");
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS model_check_job, model_check_job_history, model_check_job_periodic");
        }
    }

    // The claim's locking select scans the leased (running) jobs too, and, at InnoDB's default REPEATABLE READ, keeps them
    // locked, and locks the gaps it scans: a running job couldn't be deleted, nor a job enqueued, until the claim commits.

    private const string LockQueue = "lock-test";

    private static readonly MySqlDialect Dialect = new();

    [DockerFact]
    public async Task LockJobsSql_AtReadCommitted_BlocksNeitherAnInsertNorTheDeleteOfARunningJob()
    {
        var leased = await AddJobsAsync(continuations: false);

        var (insertTimedOut, deleteTimedOut) = await WriteWhileLockedAsync(IsolationLevel.ReadCommitted, Dialect.GetLockJobsSql(LockQueue, 10), leased);

        Assert.False(insertTimedOut, "The insert of a new job waited for the claim");
        Assert.False(deleteTimedOut, "The delete of the running job waited for the claim");
    }

    [DockerFact]
    public async Task LockJobsSql_AtRepeatableRead_BlocksAnInsertAndTheDeleteOfARunningJob()
    {
        var leased = await AddJobsAsync(continuations: false);

        var (insertTimedOut, deleteTimedOut) = await WriteWhileLockedAsync(IsolationLevel.RepeatableRead, Dialect.GetLockJobsSql(LockQueue, 10), leased);

        Assert.True(insertTimedOut, "The insert of a new job didn't wait for the claim");
        Assert.True(deleteTimedOut, "The delete of the running job didn't wait for the claim");
    }

    [DockerFact]
    public async Task LockContinuationsSql_AtReadCommitted_BlocksNeitherAnInsertNorTheDeleteOfARunningContinuation()
    {
        var leased = await AddJobsAsync(continuations: true);

        var (insertTimedOut, deleteTimedOut) = await WriteWhileLockedAsync(IsolationLevel.ReadCommitted, Dialect.GetLockContinuationsSql(LockQueue, 10), leased);

        Assert.False(insertTimedOut, "The insert of a new job waited for the claim");
        Assert.False(deleteTimedOut, "The delete of the running continuation waited for the claim");
    }

    [DockerFact]
    public async Task LockContinuationsSql_AtRepeatableRead_BlocksAnInsertAndTheDeleteOfARunningContinuation()
    {
        var leased = await AddJobsAsync(continuations: true);

        var (insertTimedOut, deleteTimedOut) = await WriteWhileLockedAsync(IsolationLevel.RepeatableRead, Dialect.GetLockContinuationsSql(LockQueue, 10), leased);

        Assert.True(insertTimedOut, "The insert of a new job didn't wait for the claim");
        Assert.True(deleteTimedOut, "The delete of the running continuation didn't wait for the claim");
    }

    /// <summary>
    /// The same, with the dialect's own claims: the writes are made while the claim's transaction holds its locks, before the lease.
    /// </summary>
    [DockerFact]
    public async Task ClaimJobs_BlocksNeitherAnInsertNorTheDeleteOfARunningJob()
    {
        var leased = await AddJobsAsync(continuations: false);

        var (claimed, insertTimedOut, deleteTimedOut) = await WriteDuringClaimAsync(leased, (db, ct) => Dialect.ClaimJobsAsync(db, LockQueue, 10, Guid.NewGuid(), 60, ct));

        Assert.Single(claimed);
        Assert.False(insertTimedOut, "The insert of a new job waited for the claim");
        Assert.False(deleteTimedOut, "The delete of the running job waited for the claim");
    }

    [DockerFact]
    public async Task ClaimContinuations_BlocksNeitherAnInsertNorTheDeleteOfARunningContinuation()
    {
        var leased = await AddJobsAsync(continuations: true);

        var (claimed, insertTimedOut, deleteTimedOut) = await WriteDuringClaimAsync(leased, (db, ct) => Dialect.ClaimContinuationsAsync(db, LockQueue, 10, Guid.NewGuid(), 60, DateTime.UtcNow, ct));

        Assert.Single(claimed);
        Assert.False(insertTimedOut, "The insert of a new job waited for the claim");
        Assert.False(deleteTimedOut, "The delete of the running continuation waited for the claim");
    }

    /// <summary>
    /// MySQL's named locks belong to the session, not to the transaction: a scheduler cycle that fails after taking the lock of the
    /// periodic jobs must release it. Otherwise its connection goes back to the pool still holding it (MySql.Data doesn't reset a
    /// pooled session), and the other nodes' cycles wait for it, and fail.
    /// </summary>
    [DockerFact]
    public async Task SchedulerCycle_ThatFails_ReleasesTheLockOfThePeriodicJobs()
    {
        // its cron expression can't be parsed: the cycle fails after taking the lock, when it schedules the first run
        var host = CreateHost(options => options
            .WithWorkerCount(0)
            .WithPeriodicJob(() => Console.WriteLine("never"), "broken", "not a cron expression"));

        await host.StartAsync();

        await WaitForAsync(() => Task.FromResult(_logs.Contains("Failed to create periodic jobs")), "the scheduler's cycle to fail");

        // no cycle runs after this
        await host.StopAsync();

        Assert.True(await IsPeriodicJobsLockFreeAsync(), "The failed cycle left the lock of the periodic jobs held");
    }

    /// <summary>
    /// From a connection of its own, not one of the pool's: a pooled connection could be the one holding the lock.
    /// </summary>
    private async Task<bool> IsPeriodicJobsLockFreeAsync()
    {
        await using var db = CreateDb();

        var pooled = db.Database.GetDbConnection();

        await using var connection = (DbConnection)Activator.CreateInstance(pooled.GetType())!;

        connection.ConnectionString = pooled.ConnectionString + ";Pooling=false";

        await connection.OpenAsync();

        await using var command = connection.CreateCommand();

        // the same database: the lock's name has the database's name
        command.CommandText = $"SELECT IS_FREE_LOCK({Dialect.GetTableLockNameSql(Dialect.XactJobSchema, Dialect.XactJobPeriodicTable)})";

        return Convert.ToInt32(await command.ExecuteScalarAsync()) == 1;
    }

    /// <summary>
    /// Adds a leased (running) job and a due one, or a leased continuation and a claimable one, scanned in that order,
    /// and returns the leased one as stored.
    /// </summary>
    private async Task<XactJob> AddJobsAsync(bool continuations)
    {
        await using var db = CreateDb();

        var now = DateTime.UtcNow;
        var leasedUntil = now.AddMinutes(10);

        if (continuations)
        {
            db.Jobs.Add(new XactJob(0, XactJobBase.AwaitingBatchScheduledAt, "T", "M()", "[]", LockQueue, leaser: Guid.NewGuid(), leasedUntil: leasedUntil)
            {
                AwaitsBatchId = Guid.NewGuid(),
                ContinuationCondition = XactJobContinuation.OnSuccess
            });

            await db.SaveChangesAsync(); // a lower id: scanned first

            db.Jobs.Add(new XactJob(0, XactJobBase.AwaitingBatchScheduledAt, "T", "M()", "[]", LockQueue)
            {
                AwaitsBatchId = Guid.NewGuid(),
                ContinuationCondition = XactJobContinuation.OnSuccess
            });
        }
        else
        {
            db.Jobs.Add(new XactJob(0, now.AddMinutes(-2), "T", "M()", "[]", LockQueue, leaser: Guid.NewGuid(), leasedUntil: leasedUntil));
            db.Jobs.Add(new XactJob(0, now.AddMinutes(-1), "T", "M()", "[]", LockQueue));
        }

        await db.SaveChangesAsync();

        return await db.Jobs.AsNoTracking().SingleAsync(j => j.Queue == LockQueue && j.LeasedUntil != null);
    }

    /// <summary>
    /// Runs the lock SQL in a transaction at <paramref name="isolationLevel"/>, and makes the writes while it's open.
    /// </summary>
    private async Task<(bool InsertTimedOut, bool DeleteTimedOut)> WriteWhileLockedAsync(IsolationLevel isolationLevel, (string Sql, object[] Parameters) lockSql, XactJob leased)
    {
        await using var db = CreateDb();

        await using var transaction = await db.Database.BeginTransactionAsync(isolationLevel);

        var locked = await db.Jobs.FromSqlRaw(lockSql.Sql, lockSql.Parameters).AsNoTracking().ToListAsync();

        Assert.Single(locked); // the leased one doesn't match

        var result = await WriteAsync(leased);

        await transaction.RollbackAsync();

        return result;
    }

    private async Task<(List<XactJob> Claimed, bool InsertTimedOut, bool DeleteTimedOut)> WriteDuringClaimAsync(XactJob leased, Func<DbContext, CancellationToken, Task<List<XactJob>>> claim)
    {
        var interceptor = new BeforeLeaseInterceptor(() => WriteAsync(leased));

        var options = new DbContextOptionsBuilder<TestDbContext>();

        fixture.Configure(options, retryOnFailure: false);

        options.AddInterceptors(interceptor);

        await using var db = new TestDbContext(options.Options);

        var claimed = await claim(db, CancellationToken.None);

        Assert.True(interceptor.Result.HasValue, "The claim didn't lease any jobs");

        return (claimed, interceptor.Result.Value.InsertTimedOut, interceptor.Result.Value.DeleteTimedOut);
    }

    /// <summary>
    /// From another connection, with a short lock wait: enqueues a job in the claimed queue, and deletes the leased job,
    /// as its worker does when it's done.
    /// </summary>
    private async Task<(bool InsertTimedOut, bool DeleteTimedOut)> WriteAsync(XactJob leased)
    {
        await using var db = CreateDb();

        await db.Database.OpenConnectionAsync();

        await db.Database.ExecuteSqlRawAsync("SET SESSION innodb_lock_wait_timeout = 2");

        var insertTimedOut = await TimesOutAsync(() =>
        {
            db.Jobs.Add(new XactJob(0, DateTime.UtcNow, "T", "M()", "[]", LockQueue));

            return db.SaveChangesAsync();
        });

        var deleteTimedOut = await TimesOutAsync(() => db.Jobs
            .Where(j => j.Queue == leased.Queue && j.ScheduledAt == leased.ScheduledAt && j.Id == leased.Id)
            .ExecuteDeleteAsync());

        return (insertTimedOut, deleteTimedOut);
    }

    private static async Task<bool> TimesOutAsync(Func<Task> write)
    {
        try
        {
            await write();

            return false;
        }
        catch (Exception ex) when (IsLockWaitTimeout(ex))
        {
            return true;
        }
    }

    private static bool IsLockWaitTimeout(Exception? ex)
    {
        for (; ex != null; ex = ex.InnerException)
        {
            if (ex.Message.Contains("Lock wait timeout exceeded")) return true;
        }

        return false;
    }

    private TestDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>();

        fixture.Configure(options, retryOnFailure: false);

        return new TestDbContext(options.Options);
    }

    /// <summary>
    /// Runs <paramref name="write"/> once, before the claim's lease statement: the claim's locks are held then.
    /// </summary>
    private sealed class BeforeLeaseInterceptor(Func<Task<(bool InsertTimedOut, bool DeleteTimedOut)>> write) : DbCommandInterceptor
    {
        public (bool InsertTimedOut, bool DeleteTimedOut)? Result { get; private set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Result == null && command.Transaction != null && command.CommandText.Contains("SET leaser"))
            {
                Result = await write();
            }

            return result;
        }
    }
}

[Collection(SqlServerCollection.Name)]
public sealed class SqlServerIntegrationTests(SqlServerFixture fixture) : DatabaseIntegrationTests(fixture)
{
    // SqlClient's pool doesn't reset a session's isolation level (sp_reset_connection keeps it): a connection an app's transaction
    // left at SERIALIZABLE comes back with it. The claims use READPAST, which SERIALIZABLE refuses (error 650).

    private const int PoolSize = 3;
    private const string LeakQueue = "leak-test";

    private static readonly SqlServerDialect Dialect = new();

    [DockerFact]
    public async Task Claims_OnConnectionsLeftAtSerializable_Succeed()
    {
        await LeaveThePoolAtSerializableAsync();

        await using (var db = CreateLeakyDb())
        {
            db.Jobs.Add(new XactJob(0, DateTime.UtcNow.AddMinutes(-1), "T", "M()", "[]", LeakQueue));
            db.Jobs.Add(new XactJob(0, XactJobBase.AwaitingBatchScheduledAt, "T", "M()", "[]", LeakQueue)
            {
                AwaitsBatchId = Guid.NewGuid(),
                ContinuationCondition = XactJobContinuation.OnSuccess
            });

            await db.SaveChangesAsync();
        }

        await LeaveThePoolAtSerializableAsync();

        await using (var db = CreateLeakyDb())
        {
            Assert.Single(await Dialect.ClaimJobsAsync(db, LeakQueue, 10, Guid.NewGuid(), 60, CancellationToken.None));
        }

        await LeaveThePoolAtSerializableAsync();

        await using (var db = CreateLeakyDb())
        {
            Assert.Single(await Dialect.ClaimContinuationsAsync(db, LeakQueue, 10, Guid.NewGuid(), 60, DateTime.UtcNow, CancellationToken.None));
        }
    }

    /// <summary>
    /// Opens every connection of the pool at once, so they're all different ones, and leaves each at SERIALIZABLE, as an app's
    /// transaction would. A statement without parameters is sent as a batch (not a call of sp_executesql), so its SET stays on the session.
    /// </summary>
    private async Task LeaveThePoolAtSerializableAsync()
    {
        List<TestDbContext> contexts = [];

        try
        {
            for (var i = 0; i < PoolSize; i++)
            {
                var db = CreateLeakyDb();

                contexts.Add(db);

                await db.Database.OpenConnectionAsync();
                await db.Database.ExecuteSqlRawAsync("SET TRANSACTION ISOLATION LEVEL SERIALIZABLE");
            }
        }
        finally
        {
            foreach (var db in contexts) await db.DisposeAsync();
        }

        // the leak this is about: a connection from the pool is still at SERIALIZABLE (4)
        await using var check = CreateLeakyDb();

        var level = await check.Database.SqlQueryRaw<short>("SELECT transaction_isolation_level AS Value FROM sys.dm_exec_sessions WHERE session_id = @@SPID").SingleAsync();

        Assert.Equal(4, level);
    }

    private TestDbContext CreateLeakyDb()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>();

        options.UseSqlServer(GetLeakyConnectionString());

        return new TestDbContext(options.Options);
    }

    /// <summary>
    /// A pool of its own, with a few connections: the ones left at SERIALIZABLE are the only ones it has.
    /// </summary>
    private string GetLeakyConnectionString()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>();

        fixture.Configure(options, retryOnFailure: false);

        using var db = new TestDbContext(options.Options);

        return new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(db.Database.GetConnectionString())
        {
            MaxPoolSize = PoolSize,
            ApplicationName = "isolation-leak-test"
        }.ConnectionString;
    }
}

[Collection(OracleCollection.Name)]
public sealed class OracleIntegrationTests(OracleFixture fixture) : DatabaseIntegrationTests(fixture);

[Collection(Postgres16Collection.Name)]
public sealed class Postgres16IntegrationTests(Postgres16Fixture fixture) : DatabaseIntegrationTests(fixture);

[Collection(Postgres17Collection.Name)]
public sealed class Postgres17IntegrationTests(Postgres17Fixture fixture) : DatabaseIntegrationTests(fixture);

[Collection(Postgres18Collection.Name)]
public sealed class Postgres18IntegrationTests(Postgres18Fixture fixture) : DatabaseIntegrationTests(fixture);

/// <summary>
/// What every database has to do the same way, with the real runner and the real SQL scripts.
/// </summary>
public abstract class DatabaseIntegrationTests(DatabaseFixture fixture) : IAsyncLifetime
{
    private const string Daily = "0 0 0 * * *";
    private const string NotPolled = "not-polled";

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(60);

    private readonly List<IHost> _hosts = [];
    private readonly IntegrationJobState _state = new();
    private protected readonly LogCapture _logs = new();

    public async Task InitializeAsync()
    {
        if (DatabaseFixture.IsDockerAvailable)
        {
            await fixture.PrepareForTestAsync();
        }
    }

    public async Task DisposeAsync()
    {
        _state.Release();

        foreach (var host in _hosts)
        {
            await host.StopAsync();
            host.Dispose();
        }
    }

    [DockerFact]
    public async Task MigrationScripts_RemoveTheLeaserIndex()
    {
        var host = CreateHost();

        var count = await WithDbAsync(host, async db =>
        {
            await db.Database.OpenConnectionAsync();

            await using var command = db.Database.GetDbConnection().CreateCommand();

            command.CommandText = fixture.CountLeaserIndexesSql;

            return Convert.ToInt32(await command.ExecuteScalarAsync());
        });

        Assert.Equal(0, count);
    }

    [DockerFact]
    public async Task Claim_TreatsSpecialCharactersInQueueNameAsData()
    {
        var host = CreateHost();

        const string queueName = "o'brien\"; --";

        await WithDbAsync(host, db =>
        {
            db.Jobs.Add(NewRow(queueName));
            db.Jobs.Add(NewRow(NotPolled));

            return db.SaveChangesAsync();
        });

        var claimed = await ClaimAsync(host, queueName, 10, Guid.NewGuid(), 60);

        Assert.Equal(queueName, Assert.Single(claimed).Queue);
    }

    [DockerFact]
    public async Task ClaimAndExtend_KeepFractionsOfASecondInTheLease()
    {
        var host = CreateHost();

        await WithDbAsync(host, db =>
        {
            db.Jobs.Add(NewRow(NotPolled));

            return db.SaveChangesAsync();
        });

        var leaser = Guid.NewGuid();

        var claimed = await ClaimAsync(host, NotPolled, 1, leaser, 60);

        AssertHasFraction(await GetLeaseAsync(host, claimed[0].Id));

        await ExecuteAsync(host, fixture.Dialect.GetExtendLeaseSql(leaser, claimed, 60));

        AssertHasFraction(await GetLeaseAsync(host, claimed[0].Id));

        static void AssertHasFraction(DateTime lease) => Assert.NotEqual(0, lease.Ticks % TimeSpan.TicksPerSecond);
    }

    [DockerFact]
    public async Task LeaseSql_OnlyTouchesGivenJobsStillLeasedByTheLeaser()
    {
        var host = CreateHost();

        await WithDbAsync(host, db =>
        {
            for (var i = 0; i < 3; i++)
            {
                db.Jobs.Add(new XactJob(0, DateTime.UtcNow.AddMinutes(-1).AddTicks(i * 13), "Type", "Method", "[]", NotPolled));
            }

            return db.SaveChangesAsync();
        });

        var leaser = Guid.NewGuid();

        var claimed = await ClaimAsync(host, NotPolled, 3, leaser, 60);

        Assert.Equal(3, claimed.Count);

        IReadOnlyCollection<XactJob> two = [claimed[0], claimed[1]];

        Assert.Equal(0, await ExecuteAsync(host, fixture.Dialect.GetExtendLeaseSql(Guid.NewGuid(), two, 3600)));
        Assert.Equal(2, await ExecuteAsync(host, fixture.Dialect.GetExtendLeaseSql(leaser, two, 3600)));

        var cutoff = DateTime.UtcNow.AddMinutes(30);

        Assert.True(await GetLeaseAsync(host, claimed[0].Id) > cutoff);
        Assert.True(await GetLeaseAsync(host, claimed[1].Id) > cutoff);
        Assert.True(await GetLeaseAsync(host, claimed[2].Id) < cutoff);

        Assert.Equal(0, await ExecuteAsync(host, fixture.Dialect.GetClearLeaseSql(Guid.NewGuid(), two)));
        Assert.Equal(2, await ExecuteAsync(host, fixture.Dialect.GetClearLeaseSql(leaser, two)));

        Assert.Equal(2, await WithDbAsync(host, db => db.Jobs.CountAsync(j => j.Leaser == null)));
    }

    [DockerFact]
    public async Task ParallelFailures_EachGetErrorCountHistoryAndReschedule()
    {
        const int jobCount = 4;

        var retryAt = DateTime.UtcNow.AddHours(1);

        var host = CreateHost(options => options.WithMaxDegreeOfParallelism(jobCount).WithRetryStrategy(new FixedRetryStrategy(retryAt)));

        var jobIds = await WithDbAsync(host, async db =>
        {
            var jobs = Enumerable.Range(0, jobCount)
                .Select(_ => db.JobEnqueue<IntegrationJob>(x => x.FailTogetherAsync(jobCount)))
                .ToList();

            await db.SaveChangesAsync();

            return jobs.Select(j => j.Id).Order().ToList();
        });

        await host.StartAsync();

        await WaitForAsync(() => WithDbAsync(host, async db => await db.JobHistory.CountAsync() >= jobCount), "history rows");

        var history = await WithDbAsync(host, db => db.JobHistory.AsNoTracking().ToListAsync());

        Assert.Equal(jobIds, history.Select(h => h.Id).Order());
        Assert.All(history, h =>
        {
            Assert.Equal(XactJobStatus.Failed, h.Status);
            Assert.Equal(1, h.ErrorCount);
        });

        var pending = await WithDbAsync(host, db => db.Jobs.AsNoTracking().Where(j => j.PeriodicJobId == null).ToListAsync());

        // a retry is the same row, moved to its retry time (an UPDATE of the primary key): it keeps its id, and has no lease
        Assert.Equal(jobIds, pending.Select(j => j.Id).Order());
        Assert.All(pending, j =>
        {
            Assert.Equal(1, j.ErrorCount);
            Assert.Equal(retryAt, j.ScheduledAt, TimeSpan.FromSeconds(1));
            Assert.Null(j.LeasedUntil);
            Assert.Null(j.Leaser);
        });
    }

    [DockerFact]
    public async Task CancelledJob_IsNotRetried_AndLosesItsWrites()
    {
        // a strategy that would retry
        var host = CreateHost(options => options.WithRetryStrategy(new FixedRetryStrategy(DateTime.UtcNow.AddHours(1))));

        var jobId = await EnqueueAsync(host, x => x.WriteAndCancelAsync());

        await host.StartAsync();

        await WaitForAsync(() => WithDbAsync(host, db => db.JobHistory.AnyAsync(h => h.Id == jobId)), "the cancel to be recorded");

        var history = await WithDbAsync(host, db => db.JobHistory.AsNoTracking().SingleAsync(h => h.Id == jobId));

        Assert.Equal(XactJobStatus.Cancelled, history.Status);
        Assert.Equal(1, history.ErrorCount);
        Assert.Equal(IntegrationJob.CancelReason, history.ErrorMessage);
        Assert.NotNull(history.ErrorStackTrace);

        Assert.False(await WithDbAsync(host, db => db.Jobs.AnyAsync(j => j.PeriodicJobId == null)));
        Assert.Equal(0, await CountMarkersAsync(host));
        Assert.False(_logs.HasErrors, _logs.ToString());
    }

    [DockerFact]
    public async Task Failure_WithLongErrorDetails_IsRecordedInFull()
    {
        const int messageLength = 5000;

        var host = CreateHost();

        var jobId = await EnqueueAsync(host, x => x.FailWithLongDetailsAsync(messageLength));

        await host.StartAsync();

        await WaitForAsync(() => WithDbAsync(host, db => db.JobHistory.AnyAsync(h => h.Id == jobId)), "the failure to be recorded");

        var history = await WithDbAsync(host, db => db.JobHistory.AsNoTracking().SingleAsync(h => h.Id == jobId));

        Assert.Equal(XactJobStatus.Cancelled, history.Status);
        Assert.Equal(messageLength, history.ErrorMessage!.Length);
        Assert.True(history.ErrorStackTrace!.Length > 2000, $"Stack trace has only {history.ErrorStackTrace.Length} characters");
    }

    [DockerFact]
    public async Task RunningJob_KeepsItsLeaseExtended_AndNoOtherWorkerClaimsIt()
    {
        const int leaseDurationInSeconds = 3;

        var host = CreateHost(options => options.WithWorkerCount(2).WithLeaseDuration(leaseDurationInSeconds));

        var jobId = await EnqueueAsync(host, x => x.BlockUntilCancelledAsync(CancellationToken.None));

        await host.StartAsync();

        await WaitForAsync(() => Task.FromResult(_state.BlockedCount == 1), "the job to start");

        var firstLease = await GetLeaseAsync(host, jobId);

        await Task.Delay(TimeSpan.FromSeconds(leaseDurationInSeconds + 2));

        Assert.True(await GetLeaseAsync(host, jobId) > firstLease);
        Assert.Equal(1, _state.BlockedCount);
    }

    [DockerFact]
    public async Task Stop_ClearsLeasesOfRunningJobs_ButNotOfOtherLeasers()
    {
        var host = CreateHost(options => options.WithMaxDegreeOfParallelism(2));

        var jobIds = new[]
        {
            await EnqueueAsync(host, x => x.BlockUntilCancelledAsync(CancellationToken.None)),
            await EnqueueAsync(host, x => x.BlockUntilCancelledAsync(CancellationToken.None)),
        };

        var otherId = await WithDbAsync(host, async db =>
        {
            var other = new XactJob(0, DateTime.UtcNow.AddMinutes(-1), "Type", "Method", "[]", QueueNames.Default,
                                    leaser: Guid.NewGuid(), leasedUntil: DateTime.UtcNow.AddHours(1));

            db.Jobs.Add(other);

            await db.SaveChangesAsync();

            return other.Id;
        });

        await host.StartAsync();

        await WaitForAsync(() => Task.FromResult(_state.BlockedCount == 2), "the jobs to start");

        await host.StopAsync();

        var jobs = await WithDbAsync(host, db => db.Jobs.AsNoTracking().Where(j => jobIds.Contains(j.Id)).ToListAsync());

        Assert.Equal(2, jobs.Count);
        Assert.All(jobs, j =>
        {
            Assert.Null(j.Leaser);
            Assert.Null(j.LeasedUntil);
            Assert.Equal(0, j.ErrorCount);
        });

        var untouched = await WithDbAsync(host, db => db.Jobs.AsNoTracking().SingleAsync(j => j.Id == otherId));

        Assert.NotNull(untouched.Leaser);
    }

    [DockerFact]
    public async Task Stop_LetsRunningJobsFinishWithinTheTimeout()
    {
        var host = CreateHost(options => options.WithShutdownTimeout(30));

        var jobId = await EnqueueAsync(host, x => x.BlockUntilReleasedAsync());

        await host.StartAsync();

        await WaitForAsync(() => Task.FromResult(_state.BlockedCount == 1), "the job to start");

        var stopping = host.StopAsync();

        await Task.Delay(TimeSpan.FromSeconds(1));

        Assert.False(stopping.IsCompleted);

        _state.Release();

        await stopping;

        var history = await WithDbAsync(host, db => db.JobHistory.AsNoTracking().SingleAsync(h => h.Id == jobId));

        Assert.Equal(XactJobStatus.Completed, history.Status);
    }

    [DockerFact]
    public async Task SlowJob_DoesNotStopShortJobsOnTheSameWorker()
    {
        const int shortJobs = 20;

        var host = CreateHost(options => options.WithMaxDegreeOfParallelism(2));

        var slowJobId = await EnqueueAsync(host, x => x.BlockUntilCancelledAsync(CancellationToken.None));

        await host.StartAsync();

        await WaitForAsync(() => Task.FromResult(_state.BlockedCount == 1), "the slow job to start");

        // added now, so that they can only run if the worker keeps polling while the slow job is running
        await WithDbAsync(host, db =>
        {
            for (var i = 0; i < shortJobs; i++)
            {
                var number = i;

                db.JobEnqueue<IntegrationJob>(x => x.Count(number));
            }

            return db.SaveChangesAsync();
        });

        await WaitForAsync(() => Task.FromResult(_state.Runs.Count == shortJobs), "the short jobs to run");

        // their rows are removed when the worker commits, right after they run
        await WaitForAsync(() => WithDbAsync(host, async db => await db.Jobs.CountAsync(j => j.PeriodicJobId == null) == 1), "the short jobs to be committed");

        var left = await WithDbAsync(host, db => db.Jobs.AsNoTracking().SingleAsync(j => j.PeriodicJobId == null));

        Assert.Equal(slowJobId, left.Id);
        Assert.NotNull(left.Leaser);
    }

    [DockerFact]
    public async Task CompetingWorkers_RunEveryJobExactlyOnce()
    {
        const int jobCount = 100;

        var host = CreateHost(options => options.WithWorkerCount(4).WithMaxDegreeOfParallelism(4));

        await WithDbAsync(host, db =>
        {
            for (var i = 0; i < jobCount; i++)
            {
                var number = i;

                db.JobEnqueue<IntegrationJob>(x => x.Count(number));
            }

            return db.SaveChangesAsync();
        });

        await host.StartAsync();

        await WaitForAsync(() => WithDbAsync(host, async db => !await db.Jobs.AnyAsync(j => j.PeriodicJobId == null)), "all jobs to finish");

        Assert.Equal(jobCount, _state.Runs.Count);
        Assert.All(_state.Runs.Values, runs => Assert.Equal(1, runs));
        Assert.False(_logs.HasErrors, _logs.ToString());
    }

    [DockerFact]
    public async Task Reconciliation_SchedulesOnlyActiveJobsWithoutARunOfTheirCurrentVersion()
    {
        var host = CreateHost();

        var (missing, inactive, oldVersion, healthy, legacy) = await WithDbAsync(host, async db =>
        {
            var template = CreateTemplate(db);

            db.PeriodicJobs.AddRange(
                NewPeriodic(template, "missing"),
                NewPeriodic(template, "inactive", isActive: false),
                NewPeriodic(template, "old-version", version: 2),
                NewPeriodic(template, "healthy"),
                NewPeriodic(template, "legacy"));

            db.Jobs.AddRange(
                NewPeriodicRow(template, "old-version", 1),
                NewPeriodicRow(template, "healthy", 1),
                NewPeriodicRow(template, "legacy", null));

            await db.SaveChangesAsync();

            return ("missing", "inactive", "old-version", "healthy", "legacy");
        });

        await host.StartAsync();

        await WaitForAsync(() => WithDbAsync(host, db => db.Jobs.AnyAsync(j => j.PeriodicJobId == missing && j.PeriodicJobVersion == 1)), "the missing run");
        await WaitForAsync(() => WithDbAsync(host, db => db.Jobs.AnyAsync(j => j.PeriodicJobId == oldVersion && j.PeriodicJobVersion == 2)), "the current version");

        // a few more cycles
        await Task.Delay(TimeSpan.FromSeconds(3));

        Assert.Equal(1, await CountRowsAsync(host, missing));
        Assert.Equal(2, await CountRowsAsync(host, oldVersion));
        Assert.Equal(1, await CountRowsAsync(host, healthy));
        Assert.Equal(1, await CountRowsAsync(host, legacy));
        Assert.Equal(0, await CountRowsAsync(host, inactive));

        await WithDbAsync(host, db => db.Jobs.Where(j => j.PeriodicJobId == healthy).ExecuteDeleteAsync());

        await WaitForAsync(() => WithDbAsync(host, db => db.Jobs.AnyAsync(j => j.PeriodicJobId == healthy)), "the deleted run to be rescheduled");

        Assert.False(_logs.HasErrors, _logs.ToString());
    }

    /// <summary>
    /// The time zone is stored with the periodic job, and read back as the same definition: ensuring it again keeps its version.
    /// </summary>
    [DockerFact]
    public async Task PeriodicJob_InATimeZone_RoundTrips_AndKeepsItsVersion()
    {
        var host = CreateHost();

        var schedule = new XactCronSchedule("0 0 9 * * *", "America/New_York");

        var version = await WithDbAsync(host, async db =>
        {
            var periodicJob = await db.JobEnsurePeriodicAsync<IntegrationJob>(x => x.Run(), "time-zone", schedule, CancellationToken.None);

            await db.SaveChangesAsync();

            return periodicJob.Version;
        });

        var (stored, scheduledAt) = await WithDbAsync(host, async db =>
        {
            var periodicJob = await db.JobEnsurePeriodicAsync<IntegrationJob>(x => x.Run(), "time-zone", schedule, CancellationToken.None);

            await db.SaveChangesAsync();

            var run = await db.Jobs.SingleAsync(j => j.PeriodicJobId == "time-zone");

            return (periodicJob, run.ScheduledAt);
        });

        Assert.Equal("America/New_York", stored.TimeZone);
        Assert.Equal(version, stored.Version);

        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(scheduledAt, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById("America/New_York"));

        Assert.Equal((9, 0, 0), (local.Hour, local.Minute, local.Second));
    }

    [DockerFact]
    public async Task WithRetryingExecutionStrategy_PeriodicJobsFromOptionsAreCreated()
    {
        if (!fixture.SupportsRetryOnFailure) return;

        var host = CreateHost(options => options.WithPeriodicJob<IntegrationJob>(x => x.Run(), "from-options", Daily), retryOnFailure: true);

        await host.StartAsync();

        await WaitForAsync(() => WithDbAsync(host, db => db.Jobs.AnyAsync(j => j.PeriodicJobId == "from-options")), "the periodic job to be created");

        Assert.False(_logs.HasErrors, _logs.ToString());
    }

    [DockerFact]
    public async Task WithRetryingExecutionStrategy_JobsAreClaimedAndRun()
    {
        if (!fixture.SupportsRetryOnFailure) return;

        var host = CreateHost(retryOnFailure: true);

        await EnqueueAsync(host, x => x.CountAsync(1));

        await host.StartAsync();

        await WaitForAsync(() => Task.FromResult(_state.Runs.Count == 1), "the job to run");
    }

    [DockerFact]
    public async Task PeriodicJobDeletingItself_CompletesWithHistory_AndDoesNotRunAgain()
    {
        // the job saves its delete on its own, without a transaction, on purpose (the default, Throw, would fail it)
        var host = CreateHost(options => options.WithSaveOutsideTransaction(XactJobSaveCheck.Ignore));

        var jobId = await WithDbAsync(host, async db =>
        {
            db.JobEnsurePeriodic<IntegrationJob>(x => x.DeletePeriodicAsync("self", CancellationToken.None), "self", Daily);

            await db.SaveChangesAsync();

            var pending = await db.Jobs.AsNoTracking().SingleAsync(j => j.PeriodicJobId == "self");

            await db.Jobs.Where(j => j.Id == pending.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.ScheduledAt, DateTime.UtcNow.AddMinutes(-1)));

            return pending.Id;
        });

        await host.StartAsync();

        await WaitForAsync(() => WithDbAsync(host, db => db.JobHistory.AnyAsync(h => h.Id == jobId)), "the history row");

        Assert.Equal(XactJobStatus.Completed, (await WithDbAsync(host, db => db.JobHistory.AsNoTracking().SingleAsync(h => h.Id == jobId))).Status);
        Assert.False(await WithDbAsync(host, db => db.PeriodicJobs.AnyAsync(p => p.Id == "self")));
        Assert.Equal(0, await CountRowsAsync(host, "self"));
    }

    [DockerFact]
    public async Task PausedJob_HasNoPendingRun_StaysPausedWhenEnsuredAgain_AndResumesWithOneRun()
    {
        var host = CreateHost();

        await WithDbAsync(host, async db =>
        {
            db.JobEnsurePeriodic<IntegrationJob>(x => x.Run(), "pausable", Daily);

            await db.SaveChangesAsync();

            Assert.True(await db.JobSetPeriodicActiveAsync("pausable", false, CancellationToken.None));

            return await db.SaveChangesAsync();
        });

        Assert.Equal(0, await CountRowsAsync(host, "pausable"));

        var periodicJob = await WithDbAsync(host, async db =>
        {
            var periodicJob = db.JobEnsurePeriodic<IntegrationJob>(x => x.Run(), "pausable", "0 0 * * * *");

            await db.SaveChangesAsync();

            return periodicJob;
        });

        Assert.False((await WithDbAsync(host, db => db.PeriodicJobs.AsNoTracking().SingleAsync(p => p.Id == "pausable"))).IsActive);
        Assert.Equal(0, await CountRowsAsync(host, "pausable"));

        await WithDbAsync(host, async db =>
        {
            Assert.True(await db.JobSetPeriodicActiveAsync("pausable", true, CancellationToken.None));

            return await db.SaveChangesAsync();
        });

        var run = await WithDbAsync(host, db => db.Jobs.AsNoTracking().SingleAsync(j => j.PeriodicJobId == "pausable"));

        Assert.Equal(periodicJob.Version, run.PeriodicJobVersion);
        Assert.True((await WithDbAsync(host, db => db.PeriodicJobs.AsNoTracking().SingleAsync(p => p.Id == "pausable"))).IsActive);
    }

    [DockerFact]
    public async Task JobPausedWhileRunning_Completes_AndDoesNotScheduleTheNextRun()
    {
        var host = CreateHost();

        var jobId = await WithDbAsync(host, async db =>
        {
            db.JobEnsurePeriodic<IntegrationJob>(x => x.BlockUntilReleasedAsync(), "paused-running", Daily);

            await db.SaveChangesAsync();

            var pending = await db.Jobs.AsNoTracking().SingleAsync(j => j.PeriodicJobId == "paused-running");

            await db.Jobs.Where(j => j.Id == pending.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.ScheduledAt, DateTime.UtcNow.AddMinutes(-1)));

            return pending.Id;
        });

        await host.StartAsync();

        await WaitForAsync(() => Task.FromResult(_state.BlockedCount == 1), "the job to start");

        await WithDbAsync(host, async db =>
        {
            Assert.True(await db.JobSetPeriodicActiveAsync("paused-running", false, CancellationToken.None));

            return await db.SaveChangesAsync();
        });

        // the running row is leased, so pausing keeps it
        Assert.Equal(1, await CountRowsAsync(host, "paused-running"));

        _state.Release();

        await WaitForAsync(() => WithDbAsync(host, db => db.JobHistory.AnyAsync(h => h.Id == jobId)), "the history row");

        Assert.Equal(XactJobStatus.Completed, (await WithDbAsync(host, db => db.JobHistory.AsNoTracking().SingleAsync(h => h.Id == jobId))).Status);
        Assert.Equal(0, await CountRowsAsync(host, "paused-running"));
        Assert.False(_logs.HasErrors, _logs.ToString());
    }

    [DockerFact]
    public async Task DeleteAndAddAgain_SkipsTheOldPendingRow_AndContinuesWithTheNewOne()
    {
        var host = CreateHost();

        var (oldJobId, newJobId, version) = await WithDbAsync(host, async db =>
        {
            db.JobEnsurePeriodic<IntegrationJob>(x => x.Run(), "again", Daily);

            await db.SaveChangesAsync();

            var oldJob = await db.Jobs.AsNoTracking().SingleAsync(j => j.PeriodicJobId == "again");

            Assert.True(await db.JobDeletePeriodicAsync("again", CancellationToken.None));

            await db.SaveChangesAsync();

            var periodicJob = db.JobEnsurePeriodic<IntegrationJob>(x => x.Run(), "again", Daily);

            await db.SaveChangesAsync();

            var newJob = await db.Jobs.AsNoTracking().SingleAsync(j => j.PeriodicJobId == "again" && j.Id != oldJob.Id);

            await db.Jobs.Where(j => j.PeriodicJobId == "again")
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.ScheduledAt, DateTime.UtcNow.AddMinutes(-1)));

            return (oldJob.Id, newJob.Id, periodicJob.Version);
        });

        await host.StartAsync();

        await WaitForAsync(() => WithDbAsync(host, async db => await db.JobHistory.CountAsync(h => h.PeriodicJobId == "again") >= 2), "both rows to be processed");

        var history = await WithDbAsync(host, db => db.JobHistory.AsNoTracking().Where(h => h.PeriodicJobId == "again").ToDictionaryAsync(h => h.Id));

        Assert.Equal(XactJobStatus.Skipped, history[oldJobId].Status);
        Assert.Equal(XactJobStatus.Completed, history[newJobId].Status);

        var pending = await WithDbAsync(host, db => db.Jobs.AsNoTracking().SingleAsync(j => j.PeriodicJobId == "again"));

        Assert.Equal(version, pending.PeriodicJobVersion);
    }

    [DockerFact]
    public async Task TwoNodesChangingADefinitionAtOnce_LeaveOneLiveRow()
    {
        var host = CreateHost();

        await WithDbAsync(host, db =>
        {
            db.JobEnsurePeriodic<IntegrationJob>(x => x.Run(), "shared", Daily);

            return db.SaveChangesAsync();
        });

        using var scopeA = host.Services.CreateScope();
        using var scopeB = host.Services.CreateScope();

        var nodeA = scopeA.ServiceProvider.GetRequiredService<TestDbContext>();
        var nodeB = scopeB.ServiceProvider.GetRequiredService<TestDbContext>();

        // both read before either saves
        nodeA.JobEnsurePeriodic<IntegrationJob>(x => x.Run(), "shared", "0 0 1 * * *");
        nodeB.JobEnsurePeriodic<IntegrationJob>(x => x.Run(), "shared", "0 0 1 * * *");

        await nodeA.SaveChangesAsync();
        await nodeB.SaveChangesAsync();

        var current = await WithDbAsync(host, db => db.PeriodicJobs.AsNoTracking().Where(p => p.Id == "shared").Select(p => p.Version).SingleAsync());
        var rows = await WithDbAsync(host, db => db.Jobs.AsNoTracking().Where(j => j.PeriodicJobId == "shared").ToListAsync());

        Assert.Equal(3, rows.Count); // the original, and one from each node
        Assert.Single(rows, j => j.PeriodicJobVersion == current);
    }

    [DockerFact]
    public async Task SuccessfulJob_CommitsItsWritesWithTheHistoryRow()
    {
        var host = CreateHost();

        var jobId = await EnqueueAsync(host, x => x.WriteWithoutSavingAsync());

        await host.StartAsync();

        await WaitForAsync(() => Task.FromResult(_state.BlockedCount == 1), "the job to start");

        _state.Release();

        await WaitForAsync(() => WithDbAsync(host, db => db.JobHistory.AnyAsync(h => h.Id == jobId)), "the history row");

        Assert.Equal(1, await CountMarkersAsync(host));
    }

    [DockerFact]
    public async Task JobThatLostItsRow_LosesItsWrites()
    {
        var host = CreateHost();

        var jobId = await EnqueueAsync(host, x => x.WriteWithoutSavingAsync());

        await AssertWritesAreLostWhenTheRowIsGoneAsync(host, jobId);
    }

    [DockerFact]
    public async Task JobThatLostItsRow_LosesWritesSavedInItsOwnOpenTransaction()
    {
        var host = CreateHost();

        var jobId = await EnqueueAsync(host, x => x.SaveInOpenTransactionAsync());

        await AssertWritesAreLostWhenTheRowIsGoneAsync(host, jobId);
    }

    /// <summary>
    /// The job's lease expired while it ran, and another worker claimed its row: the job's delete checks the leaser, so its writes are
    /// lost, and the row is left to the other worker.
    /// </summary>
    [DockerFact]
    public async Task JobWhoseRowAnotherWorkerClaimed_LosesItsWrites_AndLeavesTheRow()
    {
        var host = CreateHost();

        var jobId = await EnqueueAsync(host, x => x.WriteWithoutSavingAsync());

        await AssertWritesAreLostWhenTheRowIsGoneAsync(host, jobId, otherLeaser: Guid.NewGuid());
    }

    /// <summary>The same for a job that fails: its retry's update checks the leaser, and leaves the other worker's row as it is.</summary>
    [DockerFact]
    public async Task FailedJobWhoseRowAnotherWorkerClaimed_LeavesTheRow()
    {
        var host = CreateHost();

        var jobId = await EnqueueAsync(host, x => x.FailWhenReleasedAsync());

        await AssertWritesAreLostWhenTheRowIsGoneAsync(host, jobId, otherLeaser: Guid.NewGuid());
    }

    /// <param name="otherLeaser">Null: the row is deleted, as if another worker finished the job. Otherwise another worker claims it.</param>
    private async Task AssertWritesAreLostWhenTheRowIsGoneAsync(IHost host, long jobId, Guid? otherLeaser = null)
    {
        var job = await WithDbAsync(host, db => db.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId));

        await host.StartAsync();

        await WaitForAsync(() => Task.FromResult(_state.BlockedCount == 1), "the job to start");

        // Same effect as the lease expiring and another worker finishing the job first, or claiming it.
        // By primary key, because on SQL Server a scan would wait for the uncommitted row of the job, which waits for this.
        var row = (IQueryable<XactJob> jobs) => jobs.Where(j => j.Queue == job.Queue && j.ScheduledAt == job.ScheduledAt && j.Id == jobId);

        if (otherLeaser == null)
        {
            await WithDbAsync(host, db => row(db.Jobs).ExecuteDeleteAsync());
        }
        else
        {
            await WithDbAsync(host, db => row(db.Jobs).ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Leaser, otherLeaser)
                .SetProperty(j => j.LeasedUntil, DateTime.UtcNow.AddHours(1))));
        }

        _state.Release();

        await WaitForAsync(() => Task.FromResult(_logs.Contains("Job row is gone or claimed by another worker")), "the lost row to be logged");

        Assert.Equal(0, await CountMarkersAsync(host));
        Assert.False(await WithDbAsync(host, db => db.JobHistory.AnyAsync(h => h.Id == jobId)));

        if (otherLeaser != null)
        {
            // as the other worker claimed it: not deleted, not moved to a retry
            var left = await WithDbAsync(host, db => row(db.Jobs).AsNoTracking().SingleAsync());

            Assert.Equal(otherLeaser, left.Leaser);
            Assert.Equal(0, left.ErrorCount);
        }
    }

    /// <summary>
    /// The central promise: a job is saved with the app's data, in its transaction. One enqueued in a transaction that rolls back never
    /// exists; one in a transaction that commits runs.
    /// </summary>
    [DockerFact]
    public async Task JobEnqueuedInATransactionThatRollsBack_NeverExists_AndOneThatCommitsRuns()
    {
        var host = CreateHost();

        await WithDbAsync(host, async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();

            db.JobEnqueue<IntegrationJob>(x => x.Count(1));
            await db.SaveChangesAsync();

            await transaction.RollbackAsync();

            return 0;
        });

        await WithDbAsync(host, async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();

            db.JobEnqueue<IntegrationJob>(x => x.Count(2));
            await db.SaveChangesAsync();

            await transaction.CommitAsync();

            return 0;
        });

        await host.StartAsync();

        await WaitForAsync(() => WithDbAsync(host, async db => !await db.Jobs.AnyAsync()), "the committed job to complete");

        Assert.Equal([2], _state.Runs.Keys);
        Assert.Equal(1, await WithDbAsync(host, db => db.JobHistory.CountAsync()));
    }

    /// <summary>
    /// A worker that died holding a job (killed, or its machine lost) leaves the row leased, with no history, and its uncommitted writes
    /// gone with its connection. Here the job is claimed with the claim statement of the database and never heard of again. Another
    /// worker runs it once the lease expires, and its writes commit once.
    /// </summary>
    [DockerFact]
    public async Task JobOfAWorkerThatDied_RunsOnceOnAnotherWorker_AfterItsLeaseExpires()
    {
        const int leaseSeconds = 3;

        var host = CreateHost();

        var jobId = await EnqueueAsync(host, x => x.MarkAsync(1, 0));

        var claimedAt = DateTime.UtcNow;

        // until it's claimed: it's due by the database's clock, which can be a few milliseconds behind the app's (SQL Server on Linux)
        await WaitForAsync(async () => (await WithDbAsync(host, db => (Task<List<XactJob>>)fixture.Dialect.ClaimJobsAsync(db, QueueNames.Default, 10, Guid.NewGuid(), leaseSeconds, CancellationToken.None))).Count == 1,
            "the job to be claimed");

        await host.StartAsync();

        await WaitForAsync(() => WithDbAsync(host, db => db.JobHistory.AnyAsync(h => h.Id == jobId)), "the history row");

        var history = await WithDbAsync(host, db => db.JobHistory.AsNoTracking().SingleAsync(h => h.Id == jobId));

        Assert.Equal(XactJobStatus.Completed, history.Status);

        // the dead worker's attempt isn't a failed one: it left nothing
        Assert.Equal(0, history.ErrorCount);

        // not before the lease expired (a second of tolerance for the clocks)
        Assert.True(history.ProcessedAt >= claimedAt.AddSeconds(leaseSeconds - 1), $"Run at {history.ProcessedAt:O}, claimed at {claimedAt:O}");

        Assert.Equal([1], await MarkedNumbersAsync(host));
        Assert.False(await WithDbAsync(host, db => db.Jobs.AnyAsync(j => j.Queue != IntegrationJob.MarkerQueue)));
    }

    /// <summary>
    /// The database ends the workers' sessions again and again while they drain a backlog, as restarts or failovers do: in the
    /// middle of a claim, of a job, of a save, of a commit. The workers recover, every job completes, and its writes commit once.
    /// A commit whose connection fails may have committed or not: the worker then retries the job, or finds its row gone. A failure is
    /// recorded on another connection, tried again if that one was closed too. A claim whose response is lost leaves its jobs leased
    /// until the lease expires.
    /// </summary>
    [DockerFact]
    public async Task SessionsEndedByTheDatabaseDuringABacklog_EveryJobCompletes_AndItsWritesCommitOnce()
    {
        const int jobCount = 60;

        // a short lease: a claim whose response was lost (it committed, the connection failed before the rows came back) leaves its
        // jobs leased, as a crashed worker does, until the lease expires
        var host = CreateHost(options => options
            .WithWorkerCount(2)
            .WithMaxDegreeOfParallelism(4)
            .WithLeaseDuration(15)
            .WithRetryStrategy(new QuickRetryStrategy()));

        await WithDbAsync(host, db =>
        {
            for (var i = 0; i < jobCount; i++)
            {
                var number = i;

                db.JobEnqueue<IntegrationJob>(x => x.MarkHoldingTheConnectionAsync(number, 250));
            }

            return db.SaveChangesAsync();
        });

        await host.StartAsync();

        using var stopKilling = new CancellationTokenSource(TimeSpan.FromSeconds(6));

        var kills = 0;

        var killing = Task.Run(async () =>
        {
            while (!stopKilling.IsCancellationRequested)
            {
                await fixture.KillOtherSessionsAsync();

                kills++;

                await Task.Delay(300);
            }
        });

        // the test's own connections are ended too, and stay in the pool after the kills (ODP.NET hands them out unchecked): a failed
        // check is tried again
        try
        {
            await WaitForAsync(async () =>
            {
                try
                {
                    return !await WithDbAsync(host, db => db.Jobs.AnyAsync(j => j.Queue != IntegrationJob.MarkerQueue));
                }
                catch (Exception)
                {
                    return false;
                }
            }, "all jobs to complete", TimeSpan.FromSeconds(90));
        }
        catch (Xunit.Sdk.XunitException)
        {
            var left = await WithDbAsync(host, db => db.Jobs.AsNoTracking().Where(j => j.Queue != IntegrationJob.MarkerQueue).ToListAsync());

            Assert.Fail($"{left.Count} jobs left: {string.Join(", ", left.Select(j => $"#{j.Id} errors {j.ErrorCount} leased until {j.LeasedUntil:O}"))}\n{_logs.Errors()}");
        }

        await stopKilling.CancelAsync();
        await killing;

        // the checks below on new connections, not on ones the kills ended
        await WithDbAsync(host, db => Task.FromResult(ClearAllPools(db)));

        // the ended sessions did hit the workers: failed attempts, or errors logged (claims, saves)
        var failedAttempts = await WithDbAsync(host, db => db.JobHistory.CountAsync(h => h.Status == XactJobStatus.Failed));

        Assert.True(failedAttempts > 0 || _logs.HasErrors, $"The sessions were ended {kills} times, and nothing failed");

        Assert.Equal(Enumerable.Range(0, jobCount), await MarkedNumbersAsync(host));

        var completed = await WithDbAsync(host, db => db.JobHistory
            .Where(h => h.Status == XactJobStatus.Completed)
            .Select(h => h.Id)
            .ToListAsync());

        Assert.Equal(jobCount, completed.Count);
        Assert.Equal(jobCount, completed.Distinct().Count());
    }

    /// <summary>The numbers of the jobs whose marker is saved, once for each time it was saved, in order.</summary>
    private static async Task<List<int>> MarkedNumbersAsync(IHost host)
    {
        var args = await WithDbAsync(host, db => db.Jobs.Where(j => j.Queue == IntegrationJob.MarkerQueue).Select(j => j.MethodArgs).ToListAsync());

        return args.Select(a => System.Text.Json.JsonSerializer.Deserialize<int[]>(a)![0]).Order().ToList();
    }

    private protected IHost CreateHost(Action<XactJobsOptionsBuilder<TestDbContext>>? configure = null, bool retryOnFailure = false)
    {
        var builder = Host.CreateApplicationBuilder();

        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(_logs);

        builder.Services.AddDbContext<TestDbContext>(options => fixture.Configure(options, retryOnFailure));

        builder.Services.AddXactJobs<TestDbContext>(options =>
        {
            options
                .WithWorkerCount(1)
                .WithPollingInterval(1)
                .WithShutdownTimeout(0)
                .WithPeriodicJobReconciliationInterval(1)
                .WithRetryStrategy(new DefaultRetryStrategy(maxRetries: 0));

            configure?.Invoke(options);
        });

        builder.Services.AddSingleton(_state);
        builder.Services.AddScoped<IntegrationJob>();

        var host = builder.Build();

        _hosts.Add(host);

        return host;
    }

    private static XactJob NewRow(string queue)
    {
        return new XactJob(0, DateTime.UtcNow.AddMinutes(-1), "Type", "Method", "[]", queue);
    }

    private static XactJob CreateTemplate(TestDbContext db)
    {
        var template = db.JobEnqueue<IntegrationJob>(x => x.Run());

        db.ChangeTracker.Clear();

        return template;
    }

    private static XactJobPeriodic NewPeriodic(XactJob template, string id, bool isActive = true, int version = 1)
    {
        return new XactJobPeriodic(id, DateTime.UtcNow, DateTime.UtcNow, Daily, template.TypeName, template.MethodName, template.MethodArgs, QueueNames.Default, isActive, version);
    }

    private static XactJob NewPeriodicRow(XactJob template, string id, int? version)
    {
        return new XactJob(0, DateTime.UtcNow.AddHours(1), template.TypeName, template.MethodName, template.MethodArgs, QueueNames.Default, id, Daily, version);
    }

    private static Task<long> EnqueueAsync(IHost host, Expression<Func<IntegrationJob, Task>> expression)
    {
        return WithDbAsync(host, async db =>
        {
            var job = db.JobEnqueue(expression);

            await db.SaveChangesAsync();

            return job.Id;
        });
    }

    private async Task<List<XactJob>> ClaimAsync(IHost host, string queue, int maxJobs, Guid leaser, int leaseDurationInSeconds)
    {
        using var scope = host.Services.CreateScope();

        DbContext db = scope.ServiceProvider.GetRequiredService<TestDbContext>();

        return await fixture.Dialect.ClaimJobsAsync(db, queue, maxJobs, leaser, leaseDurationInSeconds, CancellationToken.None);
    }

    private static Task<int> ExecuteAsync(IHost host, (string Sql, object[] Parameters) statement)
    {
        return WithDbAsync(host, db => db.Database.ExecuteSqlRawAsync(statement.Sql, statement.Parameters));
    }

    private static Task<DateTime> GetLeaseAsync(IHost host, long jobId)
    {
        return WithDbAsync(host, db => db.Jobs.AsNoTracking().Where(j => j.Id == jobId).Select(j => j.LeasedUntil!.Value).SingleAsync());
    }

    private static Task<int> CountRowsAsync(IHost host, string periodicJobId)
    {
        return WithDbAsync(host, db => db.Jobs.CountAsync(j => j.PeriodicJobId == periodicJobId));
    }

    private static Task<int> CountMarkersAsync(IHost host)
    {
        return WithDbAsync(host, db => db.Jobs.CountAsync(j => j.Queue == IntegrationJob.MarkerQueue));
    }

    /// <summary>Empties the connection pools of the context's ADO.NET provider: each one has a static ClearAllPools.</summary>
    private static bool ClearAllPools(DbContext db)
    {
        var clearAllPools = db.Database.GetDbConnection().GetType().GetMethod("ClearAllPools", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes)
            ?? throw new InvalidOperationException($"{db.Database.GetDbConnection().GetType()} has no ClearAllPools");

        clearAllPools.Invoke(null, null);

        return true;
    }

    private static async Task<T> WithDbAsync<T>(IHost host, Func<TestDbContext, Task<T>> action)
    {
        using var scope = host.Services.CreateScope();

        return await action(scope.ServiceProvider.GetRequiredService<TestDbContext>());
    }

    private protected static async Task WaitForAsync(Func<Task<bool>> condition, string description, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? WaitTimeout);

        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}");

            await Task.Delay(20);
        }
    }

    public sealed class IntegrationJobState
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _allFailing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _blockedCount;
        private int _failingCount;

        public ConcurrentDictionary<int, int> Runs { get; } = new();

        public int BlockedCount => Volatile.Read(ref _blockedCount);

        public void OnBlocked() => Interlocked.Increment(ref _blockedCount);

        public void Release() => _release.TrySetResult();

        public Task WaitForReleaseAsync() => _release.Task.WaitAsync(WaitTimeout);

        public Task WaitForFailingAsync(int expected)
        {
            if (Interlocked.Increment(ref _failingCount) == expected)
            {
                _allFailing.TrySetResult();
            }

            return _allFailing.Task.WaitAsync(WaitTimeout);
        }
    }

    public sealed class IntegrationJob(TestDbContext db, IntegrationJobState state)
    {
        public const string MarkerQueue = "marker";
        public const string CancelReason = "The job can never succeed";

        public async Task WriteAndCancelAsync()
        {
            // not saved: the runner saves it with the job's row, unless the job fails
            db.JobEnqueue<IntegrationJob>(x => x.Run(), MarkerQueue);

            await Task.Yield();

            throw new XactJobCancelException(CancelReason);
        }

        public void Run()
        {
        }

        public void Count(int number) => state.Runs.AddOrUpdate(number, 1, (_, runs) => runs + 1);

        /// <summary>
        /// <see cref="MarkAsync"/>, with the job's connection open while it works, as in a job that works in a transaction: the
        /// database's ending its session fails the job.
        /// </summary>
        public async Task MarkHoldingTheConnectionAsync(int number, int delayMs)
        {
            await db.Database.OpenConnectionAsync();

            await MarkAsync(number, delayMs);
        }

        /// <summary>Writes a marker with the number, saved with the job's row: once per completed run, never for a failed one.</summary>
        public async Task MarkAsync(int number, int delayMs)
        {
            db.JobEnqueue<IntegrationJob>(x => x.Count(number), MarkerQueue);

            await Task.Delay(delayMs);
        }

        public Task CountAsync(int number)
        {
            Count(number);

            return Task.CompletedTask;
        }

        public async Task FailTogetherAsync(int expected)
        {
            await state.WaitForFailingAsync(expected);

            throw new InvalidOperationException("Failed on purpose");
        }

        public Task FailWithLongDetailsAsync(int messageLength)
        {
            ThrowFromDepth(40, new string('x', messageLength));

            return Task.CompletedTask;
        }

        private static void ThrowFromDepth(int depth, string message)
        {
            if (depth == 0) throw new InvalidOperationException(message);

            ThrowFromDepth(depth - 1, message);
        }

        public async Task BlockUntilCancelledAsync(CancellationToken cancellationToken)
        {
            state.OnBlocked();

            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        public async Task BlockUntilReleasedAsync()
        {
            state.OnBlocked();

            await state.WaitForReleaseAsync();
        }

        public async Task DeletePeriodicAsync(string id, CancellationToken cancellationToken)
        {
            await db.JobDeletePeriodicAsync(id, cancellationToken);

            await db.SaveChangesAsync(cancellationToken);
        }

        public async Task WriteWithoutSavingAsync()
        {
            AddMarker();

            await BlockUntilReleasedAsync();
        }

        public async Task FailWhenReleasedAsync()
        {
            AddMarker();

            await BlockUntilReleasedAsync();

            throw new InvalidOperationException("Failed when released");
        }

        public async Task SaveInOpenTransactionAsync()
        {
            await db.Database.BeginTransactionAsync();

            AddMarker();

            await db.SaveChangesAsync();

            await BlockUntilReleasedAsync();
        }

        private void AddMarker()
        {
            db.Jobs.Add(new XactJob(0, DateTime.UtcNow.AddHours(1), "Type", "Method", "[]", MarkerQueue));
        }
    }

    private sealed class QuickRetryStrategy : IRetryStrategy
    {
        public DateTime? GetRetryTimeUtc(XactJob job, int newErrorCount, Exception exception) => newErrorCount <= 100 ? DateTime.UtcNow.AddMilliseconds(100) : null;
    }

    private sealed class FixedRetryStrategy(DateTime retryAt) : IRetryStrategy
    {
        public DateTime? GetRetryTimeUtc(XactJob job, int newErrorCount, Exception exception) => retryAt;
    }

    private protected sealed class LogCapture : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<(LogLevel Level, string Message)> _entries = new();

        public bool HasErrors => _entries.Any(e => e.Level >= LogLevel.Error);

        public bool Contains(string text) => _entries.Any(e => e.Message.Contains(text));

        /// <summary>The warnings and errors, each one once with its count, for a failure's message.</summary>
        public string Errors() => string.Join(Environment.NewLine, _entries
            .Where(e => e.Level >= LogLevel.Warning)
            .GroupBy(e => $"{e.Level}: {e.Message[..Math.Min(e.Message.Length, 200)]}")
            .Select(g => $"{g.Count()} x {g.Key}"));

        public override string ToString() => string.Join(Environment.NewLine, _entries.Select(e => $"{e.Level}: {e.Message}"));

        public ILogger CreateLogger(string categoryName) => this;

        public void Dispose()
        {
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
            {
                _entries.Enqueue((logLevel, $"{formatter(state, exception)} {exception}"));
            }
        }
    }
}

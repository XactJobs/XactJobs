using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XactJobs.Internal;

namespace XactJobs.Tests;

/// <summary>
/// The hosts a job may run on, or not: <see cref="JobHostsScenarios"/> on SQLite, with the schema from the SQL scripts, the workers of a
/// host, and the checks of the host ids.
/// </summary>
public sealed class SqliteJobHostsTests : IAsyncLifetime
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(30);

    // this connection keeps the memory DB alive during the test
    private readonly SqliteConnection _memoryConnection;
    private readonly JobHostsScenarios _scenarios;
    private readonly string _connectionString = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;";
    private readonly LogCollector _logs = new();

    private IHost? _host;

    public SqliteJobHostsTests()
    {
        _memoryConnection = new SqliteConnection(_connectionString);
        _scenarios = new JobHostsScenarios(options => options.UseSqlite(_connectionString));
    }

    public async Task InitializeAsync()
    {
        await _memoryConnection.OpenAsync();

        foreach (var script in GetSqliteMigrationScripts())
        {
            await using var command = _memoryConnection.CreateCommand();

            command.CommandText = await File.ReadAllTextAsync(script);

            await command.ExecuteNonQueryAsync();
        }
    }

    public async Task DisposeAsync()
    {
        if (_host != null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }

        await _memoryConnection.DisposeAsync();
    }

    [Fact]
    public Task Claims_TakeOnlyTheJobsTheHostMayRun() => _scenarios.Claims_TakeOnlyTheJobsTheHostMayRun();

    [Fact]
    public Task ContinuationClaims_TakeOnlyTheContinuationsTheHostMayRun() => _scenarios.ContinuationClaims_TakeOnlyTheContinuationsTheHostMayRun();

    [Fact]
    public Task Dashboard_CancelAndRetry_KeepTheHosts() => _scenarios.Dashboard_CancelAndRetry_KeepTheHosts();

    [Fact]
    public Task PeriodicJob_RunsGetItsHosts_AndAChangeIsANewVersion() => _scenarios.PeriodicJob_RunsGetItsHosts_AndAChangeIsANewVersion();

    [Fact]
    public void Schedule_KeepsItsHosts_WithItsOtherSettings()
    {
        var schedule = new XactCronSchedule(Cron.Daily(TimeSpan.FromHours(9)), "Europe/Zagreb") { Exclusions = "12-25" }
            .OnHosts("B", "a")
            .NotOnHosts("c");

        Assert.Equal((Cron.Daily(TimeSpan.FromHours(9)), "Europe/Zagreb", "12-25"), (schedule.CronExpression, schedule.TimeZone, schedule.Exclusions));
        Assert.Equal((";a;b;", ";c;"), (schedule.HostsAllowed, schedule.HostsForbidden));
        Assert.Equal($"{Cron.Daily(TimeSpan.FromHours(9))} (Europe/Zagreb), except 12-25, on hosts ;a;b;, not on hosts ;c;", schedule.ToString());

        // a value: the same hosts make the same schedule
        Assert.Equal(schedule, new XactCronSchedule(Cron.Daily(TimeSpan.FromHours(9)), "Europe/Zagreb") { Exclusions = "12-25" }.NotOnHosts("C").OnHosts("a", "b"));

        Assert.Throws<ArgumentException>(() => ((XactCronSchedule)Cron.Daily()).OnHosts("a;b"));
    }

    [Fact]
    public async Task Workers_RunTheJobsOfTheirHost_AndLeaveTheOthers()
    {
        CreateHost(o => o.WithHostId(" Node-1 "));

        var other = await EnqueueAsync(db => db.JobEnqueue<HostJobs>(x => x.Run()).OnHosts("node-2"));
        var forbidden = await EnqueueAsync(db => db.JobEnqueue<HostJobs>(x => x.Run()).NotOnHosts("NODE-1"));
        var mine = await EnqueueAsync(db => db.JobEnqueue<HostJobs>(x => x.Run()).OnHosts("NODE-1", "node-2"));

        await _host!.StartAsync();

        // the claim that took it also saw the others, which were due before it
        var history = await WaitForHistoryAsync(mine.Id);

        Assert.Equal(XactJobStatus.Completed, history.Status);
        Assert.Equal(";node-1;node-2;", history.HostsAllowed);

        await using var db = CreateDb();

        foreach (var waiting in new[] { other, forbidden })
        {
            var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == waiting.Id);

            Assert.Null(job.Leaser);
        }

        Assert.Equal(1, _logs.Count("Starting the workers of host node-1"));
    }

    [Fact]
    public async Task PeriodicJobMovedToAnotherHost_ItsOldRunCanBeSkippedByAnyHost()
    {
        const string hourly = "0 0 * * * *";

        // on a host that's gone
        await using (var db = CreateDb())
        {
            db.JobEnsurePeriodic<HostJobs>(x => x.Run(), "moved", new XactCronSchedule(hourly).OnHosts("gone"));

            await db.SaveChangesAsync();
        }

        CreateHost(o => o
            .WithHostId("node-1")
            .WithPeriodicJob<HostJobs>(x => x.Run(), "moved", new XactCronSchedule(hourly).OnHosts("node-1")));

        await _host!.StartAsync();

        // the scheduler's first cycle ensures the new version, then clears the hosts of the old one's run
        var deadline = DateTime.UtcNow + WaitTimeout;

        while (true)
        {
            await using var db = CreateDb();

            var version = (await db.PeriodicJobs.AsNoTracking().SingleAsync(p => p.Id == "moved")).Version;
            var runs = await db.Jobs.AsNoTracking().Where(j => j.PeriodicJobId == "moved").ToListAsync();

            if (runs.Count == 2 && runs.Single(j => j.PeriodicJobVersion != version).HostsAllowed == null)
            {
                Assert.Equal(";node-1;", runs.Single(j => j.PeriodicJobVersion == version).HostsAllowed);
                break;
            }

            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the old run's hosts to be cleared");

            await Task.Delay(50);
        }

        Assert.Equal(1, _logs.Count("Cleared the hosts of 1 pending runs"));
    }

    [Fact]
    public async Task Workers_WithoutAHostId_AreTheMachine()
    {
        CreateHost();

        var job = await EnqueueAsync(db => db.JobEnqueue<HostJobs>(x => x.Run()).OnHosts(Environment.MachineName));

        await _host!.StartAsync();

        Assert.Equal(XactJobStatus.Completed, (await WaitForHistoryAsync(job.Id)).Status);
        Assert.Equal(Environment.MachineName.ToLowerInvariant(), XactJobHosts.ResolveHostId(null));
    }

    [Fact]
    public async Task Hosts_AreNormalized_WithoutDuplicates_InOrder()
    {
        await using var db = CreateDb();

        var job = db.JobEnqueue<HostJobs>(x => x.Run()).OnHosts(" b ", "A", "a").NotOnHosts(["C"]);

        Assert.Equal(";a;b;", job.HostsAllowed);
        Assert.Equal(";c;", job.HostsForbidden);

        // replaces the hosts set before
        job.OnHosts("d");

        Assert.Equal(";d;", job.HostsAllowed);
        Assert.Equal(";c;", job.HostsForbidden);

        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("a;b")]
    public async Task InvalidHostIds_AreRefused(string hostId)
    {
        await using var db = CreateDb();

        var job = db.JobEnqueue<HostJobs>(x => x.Run());

        Assert.Throws<ArgumentException>(() => job.OnHosts(hostId));
        Assert.Throws<ArgumentException>(() => job.NotOnHosts("ok", hostId));
        Assert.Throws<ArgumentException>(() => new XactJobsOptionsBuilder<TestDbContext>().WithHostId(hostId));
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddXactJobs<TestDbContext>(o => o.Options.HostId = hostId));

        Assert.Null(job.HostsAllowed);
        Assert.Null(job.HostsForbidden);
    }

    [Fact]
    public async Task EmptyAndTooLongLists_AreRefused()
    {
        await using var db = CreateDb();

        var job = db.JobEnqueue<HostJobs>(x => x.Run());

        Assert.Throws<ArgumentException>(() => job.OnHosts());
        Assert.Throws<ArgumentException>(() => job.NotOnHosts(Enumerable.Empty<string>()));

        // 200 hosts of 10 characters, with their separators
        Assert.Throws<ArgumentException>(() => job.OnHosts(Enumerable.Range(0, 200).Select(i => $"host-{i:D5}")));

        Assert.Null(job.HostsAllowed);
    }

    [Fact]
    public async Task Hosts_CantBeSet_OnASavedJob()
    {
        await using var db = CreateDb();

        var job = db.JobEnqueue<HostJobs>(x => x.Run());

        await db.SaveChangesAsync();

        Assert.Throws<InvalidOperationException>(() => job.OnHosts("a"));
        Assert.Throws<InvalidOperationException>(() => job.NotOnHosts("a"));
        Assert.Throws<InvalidOperationException>(() => new XactJob(0, DateTime.UtcNow, "T", "M()", "[]", QueueNames.Default).OnHosts("a"));
    }

    [Fact]
    public async Task Hosts_OfJobsInABatch_AndOfContinuations()
    {
        Guid batchId;

        await using (var db = CreateDb())
        {
            var batch = db.JobBatch();

            // the batch's methods return the batch: its jobs are in Jobs
            batch.Enqueue<HostJobs>(x => x.Run());
            batch.Jobs[0].OnHosts("a");
            batch.ContinueWith<HostJobs>(x => x.Run()).NotOnHosts("b");

            await db.SaveChangesAsync();

            batchId = batch.Id;
        }

        await using (var db = CreateDb())
        {
            Assert.Equal(";a;", (await db.Jobs.SingleAsync(j => j.BatchId == batchId)).HostsAllowed);
            Assert.Equal(";b;", (await db.Jobs.SingleAsync(j => j.AwaitsBatchId == batchId)).HostsForbidden);
        }
    }

    private void CreateHost(Action<XactJobsOptionsBuilder<TestDbContext>>? configure = null)
    {
        var builder = Host.CreateApplicationBuilder();

        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(_logs);

        builder.Services.AddDbContext<TestDbContext>(options => options.UseSqlite(_connectionString));

        builder.Services.AddXactJobs<TestDbContext>(options =>
        {
            options
                .WithWorkerCount(1)
                .WithPollingInterval(1);

            configure?.Invoke(options);
        });

        _host = builder.Build();
    }

    private async Task<XactJob> EnqueueAsync(Func<TestDbContext, XactJob> enqueue)
    {
        await using var db = CreateDb();

        var job = enqueue(db);

        await db.SaveChangesAsync();

        return job;
    }

    private TestDbContext CreateDb() => new(new DbContextOptionsBuilder<TestDbContext>().UseSqlite(_connectionString).Options);

    private async Task<XactJobHistory> WaitForHistoryAsync(long jobId)
    {
        var deadline = DateTime.UtcNow + WaitTimeout;

        while (true)
        {
            await using (var db = CreateDb())
            {
                var history = await db.JobHistory.AsNoTracking().FirstOrDefaultAsync(h => h.Id == jobId);

                if (history != null) return history;
            }

            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for the history of job {jobId}");

            await Task.Delay(50);
        }
    }

    private static IEnumerable<string> GetSqliteMigrationScripts()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory != null && !Directory.Exists(Path.Combine(directory.FullName, "sql", "v0.1.0")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);

        return new DirectoryInfo(Path.Combine(directory.FullName, "sql"))
            .GetDirectories("v*")
            .OrderBy(d => Version.Parse(d.Name[1..]))
            .Select(d => Path.Combine(d.FullName, $"xact-jobs-sqlite-{d.Name}.sql"))
            .Where(File.Exists);
    }

    public sealed class HostJobs
    {
        public void Run() { }
    }

    private sealed class LogCollector : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public int Count(string text) => _messages.Count(m => m.Contains(text));

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            _messages.Enqueue(formatter(state, exception));
        }

        public void Dispose() { }
    }
}

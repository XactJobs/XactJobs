using Microsoft.EntityFrameworkCore;
using XactJobs.Internal;
using XactJobs.UI.Services;
using XactJobs.UI.Services.Models;

namespace XactJobs.Tests;

/// <summary>
/// The hosts a job may run on (<see cref="XactJob.OnHosts(IEnumerable{string})"/>) or not (<see cref="XactJob.NotOnHosts(IEnumerable{string})"/>):
/// the claims only take the jobs the host may run, and the copies of a job keep its hosts. The scenarios run on every database: see
/// <c>Databases/JobHostsIntegrationTests</c> and <see cref="SqliteJobHostsTests"/>.
/// </summary>
public sealed class JobHostsScenarios(Action<DbContextOptionsBuilder> configure)
{
    // (description, the hosts set on the job, whether host-a may run it, whether host-b may)
    private static readonly (string Name, Func<XactJob, XactJob> Hosts, bool OnA, bool OnB)[] Cases =
    [
        ("any host", j => j, true, true),
        ("on host-a, set in capitals", j => j.OnHosts("HOST-A"), true, false),
        ("on host-a and host-b", j => j.OnHosts("host-a", "host-b"), true, true),
        ("not on host-a", j => j.NotOnHosts("host-a"), false, true),
        ("on host-b", j => j.OnHosts("host-b"), false, true),
        ("on and not on host-a", j => j.OnHosts("host-a").NotOnHosts("host-a"), false, false),
        // whole names only: host-a is not host-ab
        ("on host-ab", j => j.OnHosts("host-ab"), false, false),
        ("not on host-ab, nor host-bb", j => j.NotOnHosts("host-ab", "host-bb"), true, true),
        ("on host-a, not on host-b", j => j.OnHosts("host-a").NotOnHosts("host-b"), true, false),
    ];

    /// <summary>
    /// Each host claims only the jobs it may run: allowed (or no list) and not forbidden, by whole names, without case.
    /// </summary>
    public async Task Claims_TakeOnlyTheJobsTheHostMayRun()
    {
        foreach (var (queue, host, expected) in new[] { ("hosts-a", "host-a", Cases.Where(c => c.OnA)), ("hosts-b", "host-b", Cases.Where(c => c.OnB)) })
        {
            var ids = new Dictionary<long, string>();

            await using (var db = CreateDb())
            {
                var jobs = Cases.Select(c => (c.Name, Job: c.Hosts(db.JobEnqueue<HostsJob>(x => x.Run(c.Name), queue)))).ToList();

                await db.SaveChangesAsync();

                foreach (var (name, job) in jobs) ids[job.Id] = name;
            }

            await using (var db = CreateDb())
            {
                var claimed = await db.GetSqlDialect().ClaimJobsAsync(db, queue, 100, Guid.NewGuid(), 60, CancellationToken.None, host);

                Assert.Equal(expected.Select(c => c.Name).Order(), claimed.Select(j => ids[j.Id]).Order());
            }
        }
    }

    /// <summary>
    /// The continuations of a finished batch too: a continuation has its own hosts.
    /// </summary>
    public async Task ContinuationClaims_TakeOnlyTheContinuationsTheHostMayRun()
    {
        const string queue = "hosts-continuations";

        long parentId, continuationId;

        await using (var db = CreateDb())
        {
            var parent = db.JobEnqueue<HostsJob>(x => x.Run("parent"), queue).OnHosts("host-a");
            var continuation = parent.ContinueWith<HostsJob>(x => x.Run("continuation"), queue: queue).OnHosts("host-b");

            await db.SaveChangesAsync();

            (parentId, continuationId) = (parent.Id, continuation.Id);
        }

        await using (var db = CreateDb())
        {
            // the batch is finished
            await db.Jobs.Where(j => j.Queue == queue && j.Id == parentId).ExecuteDeleteAsync();

            var dialect = db.GetSqlDialect();

            Assert.Empty(await dialect.ClaimContinuationsAsync(db, queue, 10, Guid.NewGuid(), 60, DateTime.UtcNow, CancellationToken.None, "host-a"));

            var claimed = Assert.Single(await dialect.ClaimContinuationsAsync(db, queue, 10, Guid.NewGuid(), 60, DateTime.UtcNow, CancellationToken.None, "host-b"));

            Assert.Equal(continuationId, claimed.Id);
            Assert.Equal(";host-b;", claimed.HostsAllowed);
        }
    }

    /// <summary>
    /// The history keeps the hosts (the dashboard's Cancel), and the dashboard's Retry enqueues the job with them again.
    /// </summary>
    public async Task Dashboard_CancelAndRetry_KeepTheHosts()
    {
        const string queue = "hosts-dashboard";

        XactJob job;

        await using (var db = CreateDb())
        {
            job = db.JobEnqueue<HostsJob>(x => x.Run("dashboard"), queue).OnHosts("host-a", "host-b").NotOnHosts("host-c");

            await db.SaveChangesAsync();
        }

        await using (var db = CreateDb())
        {
            var result = await new XactJobsUIService<TestDbContext>(db).CancelJobAsync(JobKey.Of(job), cancelledBy: null);

            Assert.Equal(ActionStatus.Done, result.Status);
        }

        await using (var db = CreateDb())
        {
            var history = await db.JobHistory.AsNoTracking().SingleAsync(h => h.Id == job.Id);

            Assert.Equal(";host-a;host-b;", history.HostsAllowed);
            Assert.Equal(";host-c;", history.HostsForbidden);

            var result = await new XactJobsUIService<TestDbContext>(db).RetryJobAsync(job.Id);

            Assert.Equal(ActionStatus.Done, result.Status);
        }

        await using (var db = CreateDb())
        {
            var retried = await db.Jobs.AsNoTracking().SingleAsync(j => j.Queue == queue);

            Assert.NotEqual(job.Id, retried.Id);
            Assert.Equal(";host-a;host-b;", retried.HostsAllowed);
            Assert.Equal(";host-c;", retried.HostsForbidden);
        }
    }

    private TestDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>();

        configure(options);

        return new TestDbContext(options.Options);
    }

    public sealed class HostsJob
    {
        public void Run(string name) { }
    }
}

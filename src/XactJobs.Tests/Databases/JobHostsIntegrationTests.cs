using XactJobs.Tests.Postgres;

namespace XactJobs.Tests.Databases;

// The class names start with the database, so a filter like "XactJobs.Tests.Databases.Oracle" runs all the suites of one database.

#if MYSQL
[Collection(OfficialMySqlCollection.Name)]
public sealed class OfficialMySqlJobHostsTests(OfficialMySqlFixture fixture) : JobHostsIntegrationTests(fixture);
#endif

#if POMELO
[Collection(PomeloMySqlCollection.Name)]
public sealed class PomeloMySqlJobHostsTests(PomeloMySqlFixture fixture) : JobHostsIntegrationTests(fixture);
#endif

[Collection(SqlServerCollection.Name)]
public sealed class SqlServerJobHostsTests(SqlServerFixture fixture) : JobHostsIntegrationTests(fixture);

#if ORACLE
[Collection(OracleCollection.Name)]
public sealed class OracleJobHostsTests(OracleFixture fixture) : JobHostsIntegrationTests(fixture);
#endif

[Collection(Postgres16Collection.Name)]
public sealed class Postgres16JobHostsTests(Postgres16Fixture fixture) : JobHostsIntegrationTests(fixture);

[Collection(Postgres17Collection.Name)]
public sealed class Postgres17JobHostsTests(Postgres17Fixture fixture) : JobHostsIntegrationTests(fixture);

[Collection(Postgres18Collection.Name)]
public sealed class Postgres18JobHostsTests(Postgres18Fixture fixture) : JobHostsIntegrationTests(fixture);

/// <summary>
/// <see cref="JobHostsScenarios"/> on every database, with the schema from the SQL scripts.
/// </summary>
public abstract class JobHostsIntegrationTests(DatabaseFixture fixture) : IAsyncLifetime
{
    private readonly JobHostsScenarios _scenarios = new(options => fixture.Configure(options, retryOnFailure: false));

    public async Task InitializeAsync()
    {
        if (DatabaseFixture.IsDockerAvailable)
        {
            await fixture.PrepareForTestAsync();
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [DockerFact]
    public Task Claims_TakeOnlyTheJobsTheHostMayRun() => _scenarios.Claims_TakeOnlyTheJobsTheHostMayRun();

    [DockerFact]
    public Task ContinuationClaims_TakeOnlyTheContinuationsTheHostMayRun() => _scenarios.ContinuationClaims_TakeOnlyTheContinuationsTheHostMayRun();

    [DockerFact]
    public Task Dashboard_CancelAndRetry_KeepTheHosts() => _scenarios.Dashboard_CancelAndRetry_KeepTheHosts();

    [DockerFact]
    public Task PeriodicJob_RunsGetItsHosts_AndAChangeIsANewVersion() => _scenarios.PeriodicJob_RunsGetItsHosts_AndAChangeIsANewVersion();
}

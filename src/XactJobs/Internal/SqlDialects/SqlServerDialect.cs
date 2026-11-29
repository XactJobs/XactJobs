// Copyright (c) 2025 XactJobs
// Licensed under the MIT License. See LICENSE in the repository root.

using Microsoft.EntityFrameworkCore;
using System.Data;

namespace XactJobs.Internal.SqlDialects
{
    internal class SqlServerDialect : ISqlDialect
    {
        /// <param name="schema">The schema of XactJobs' tables, XactJobs by default.</param>
        public SqlServerDialect(string? schema = null)
        {
            XactJobSchema = SqlDialectExtensions.CheckSchemaName(schema, "XactJobs", @"^[A-Za-z_][A-Za-z0-9_]{0,127}$");
        }

        public bool HasSchemaSupport { get; } = true;

        public string XactJobSchema { get; }
        public string XactJobTable { get; } = "Job";
        public string XactJobHistoryTable { get; } = "JobHistory";
        public string XactJobPeriodicTable { get; } = "JobPeriodic";

        public string PrimaryKeyPrefix { get; } = "PK";
        public string IndexPrefix { get; } = "IX";

        public string ColId { get; } = "Id";
        public string ColCreatedAt { get; } = "CreatedAt";
        public string ColScheduledAt { get; } = "ScheduledAt";
        public string ColProcessedAt { get; } = "ProcessedAt";
        public string ColLeasedUntil { get; } = "LeasedUntil";
        public string ColLeaser { get; } = "Leaser";
        public string ColTypeName { get; } = "TypeName";
        public string ColMethodName { get; } = "MethodName";
        public string ColMethodArgs { get; } = "MethodArgs";
        public string ColStatus { get; } = "Status";
        public string ColQueue { get; } = "Queue";
        public string ColPeriodicJobId { get; } = "PeriodicJobId";
        public string ColPeriodicJobVersion { get; } = "PeriodicJobVersion";
        public string ColErrorCount { get; } = "ErrorCount";
        public string ColErrorTime { get; } = "ErrorTime";
        public string ColErrorMessage { get; } = "ErrorMessage";
        public string ColErrorStackTrace { get; } = "ErrorStackTrace";
        public string ColCronExpression { get; } = "CronExpression";
        public string ColUpdatedAt { get; } = "UpdatedAt";
        public string ColIsActive { get; } = "IsActive";
        public string ColVersion { get; } = "Version";
        public string ColBatchId { get; } = "BatchId";
        public string ColTraceParent { get; } = "TraceParent";
        public string ColState { get; } = "State";
        public string ColTimeZone { get; } = "TimeZone";
        public string ColExclusions { get; } = "Exclusions";
        public string ColPreviousState { get; } = "PreviousState";
        public string ColAwaitsBatchId { get; } = "AwaitsBatchId";
        public string ColContinuationCondition { get; } = "ContinuationCondition";
        public string ColOriginallyScheduledAt { get; } = "OriginallyScheduledAt";
        public string ColHostsAllowed { get; } = "HostsAllowed";
        public string ColHostsForbidden { get; } = "HostsForbidden";

        public string DateTimeColumnType { get; } = "datetime2";

        public IsolationLevel? ClaimIsolationLevel { get; } = null;

        public Task<List<XactJob>> ClaimJobsAsync(DbContext db, string? queueName, int maxJobs, Guid leaser, int leaseDurationInSeconds, CancellationToken cancellationToken, string? hostId = null)
        {
            return SqlDialectExtensions.ClaimJobsInOneStatementAsync(db, GetFetchJobsSql(queueName, maxJobs, leaser, leaseDurationInSeconds, hostId), cancellationToken);
        }

        // The claims set their isolation level: SqlClient's pool doesn't reset it (sp_reset_connection keeps it), so a connection an app
        // left at SERIALIZABLE or SNAPSHOT would come back with it, and READPAST is only allowed in READ COMMITTED and REPEATABLE READ
        // (error 650). In the same batch, so it costs no round trip.
        private const string ReadCommitted = "SET TRANSACTION ISOLATION LEVEL READ COMMITTED;";

        public (string Sql, object[] Parameters) GetFetchJobsSql(string? queueName, int maxJobs, Guid leaser, int leaseDurationInSeconds, string? hostId = null) => ($@"
{ReadCommitted}
WITH cte AS (
    SELECT TOP ({{0}}) [{ColId}], [{ColQueue}], [{ColScheduledAt}]
    FROM [{XactJobSchema}].[{XactJobTable}] WITH (UPDLOCK, READPAST, ROWLOCK)
    WHERE [{ColScheduledAt}] <= SYSUTCDATETIME()
      AND [{ColQueue}] = {{1}}
      AND ([{ColLeasedUntil}] IS NULL OR [{ColLeasedUntil}] < SYSUTCDATETIME()){HostsFilter("", 2)}
    ORDER BY [{ColScheduledAt}]
)
UPDATE target
SET [{ColLeaser}] = {{4}},
    [{ColLeasedUntil}] = DATEADD(SECOND, {{5}}, SYSUTCDATETIME())
OUTPUT inserted.*
FROM [{XactJobSchema}].[{XactJobTable}] AS target
INNER JOIN cte ON -- we need to join on the entire PK
    target.[{ColId}] = cte.[{ColId}]
    AND target.[{ColQueue}] = cte.[{ColQueue}]
    AND target.[{ColScheduledAt}] = cte.[{ColScheduledAt}]
", [maxJobs, queueName ?? QueueNames.Default, XactJobHosts.Key(hostId), XactJobHosts.Key(hostId), leaser, leaseDurationInSeconds]);

        public Task<List<XactJob>> ClaimContinuationsAsync(DbContext db, string? queueName, int maxJobs, Guid leaser, int leaseDurationInSeconds, DateTime claimedAt, CancellationToken cancellationToken, string? hostId = null)
        {
            return SqlDialectExtensions.ClaimJobsInOneStatementAsync(db, GetFetchContinuationsSql(queueName, maxJobs, leaser, leaseDurationInSeconds, claimedAt, hostId), cancellationToken);
        }

        // The batch's jobs are read without READPAST, so a job that's being retried is waited for instead of skipped. HOLDLOCK locks the
        // range of the batch in its index until the claim commits: without it, locking READ COMMITTED (no snapshot isolation) reads row by
        // row, and can miss a row that a retry or Run now moves (the scheduled time is part of the key) to a place it already passed.
        // Only that batch's range: other batches and other jobs aren't blocked.
        public (string Sql, object[] Parameters) GetFetchContinuationsSql(string? queueName, int maxJobs, Guid leaser, int leaseDurationInSeconds, DateTime claimedAt, string? hostId = null) => ($@"
{ReadCommitted}
WITH cte AS (
    SELECT TOP ({{0}}) c.[{ColId}], c.[{ColQueue}], c.[{ColScheduledAt}]
    FROM [{XactJobSchema}].[{XactJobTable}] AS c WITH (UPDLOCK, READPAST, ROWLOCK)
    WHERE c.[{ColQueue}] = {{1}}
      AND c.[{ColScheduledAt}] = {{2}}
      AND c.[{ColAwaitsBatchId}] IS NOT NULL
      AND (c.[{ColLeasedUntil}] IS NULL OR c.[{ColLeasedUntil}] < SYSUTCDATETIME()){HostsFilter("c.", 3)}
      AND NOT EXISTS (SELECT 1 FROM [{XactJobSchema}].[{XactJobTable}] AS b WITH (HOLDLOCK) WHERE b.[{ColBatchId}] = c.[{ColAwaitsBatchId}])
    ORDER BY c.[{ColId}]
)
UPDATE target
SET [{ColLeaser}] = {{5}},
    [{ColLeasedUntil}] = DATEADD(SECOND, {{6}}, SYSUTCDATETIME()),
    [{ColOriginallyScheduledAt}] = COALESCE(target.[{ColOriginallyScheduledAt}], {{7}})
OUTPUT inserted.*
FROM [{XactJobSchema}].[{XactJobTable}] AS target
INNER JOIN cte ON
    target.[{ColId}] = cte.[{ColId}]
    AND target.[{ColQueue}] = cte.[{ColQueue}]
    AND target.[{ColScheduledAt}] = cte.[{ColScheduledAt}]
", [maxJobs, queueName ?? QueueNames.Default, XactJobBase.AwaitingBatchScheduledAt, XactJobHosts.Key(hostId), XactJobHosts.Key(hostId), leaser, leaseDurationInSeconds, claimedAt]);

        /// <summary>
        /// The jobs the host may run: its key (<see cref="XactJobHosts.Key"/>) is in parameter <paramref name="parameter"/> and the next one.
        /// </summary>
        private string HostsFilter(string prefix, int parameter) => $@"
      AND ({prefix}[{ColHostsAllowed}] IS NULL OR CHARINDEX({{{parameter}}}, {prefix}[{ColHostsAllowed}]) > 0)
      AND ({prefix}[{ColHostsForbidden}] IS NULL OR CHARINDEX({{{parameter + 1}}}, {prefix}[{ColHostsForbidden}]) = 0)";

        public (string Sql, object[] Parameters) GetExtendLeaseSql(Guid leaser, IReadOnlyCollection<XactJob> jobs, int leaseDurationInSeconds)
        {
            List<object> parameters = [leaseDurationInSeconds, leaser];

            var jobKeys = SqlDialectExtensions.BuildJobKeysPredicate(jobs, parameters, $"[{ColQueue}]", $"[{ColScheduledAt}]", $"[{ColId}]");

            return ($@"
UPDATE [{XactJobSchema}].[{XactJobTable}]
SET [{ColLeasedUntil}] = DATEADD(SECOND, {{0}}, SYSUTCDATETIME())
WHERE [{ColLeaser}] = {{1}}
  AND ({jobKeys})
", parameters.ToArray());
        }

        public (string Sql, object[] Parameters) GetClearLeaseSql(Guid leaser, IReadOnlyCollection<XactJob> jobs)
        {
            List<object> parameters = [leaser];

            var jobKeys = SqlDialectExtensions.BuildJobKeysPredicate(jobs, parameters, $"[{ColQueue}]", $"[{ColScheduledAt}]", $"[{ColId}]");

            return ($@"
UPDATE [{XactJobSchema}].[{XactJobTable}]
SET [{ColLeaser}] = NULL, [{ColLeasedUntil}] = NULL
WHERE [{ColLeaser}] = {{0}}
  AND ({jobKeys})
", parameters.ToArray());
        }

        // the recursive part can't have an aggregate, TOP or a subquery: the first row by ROW_NUMBER instead, which SQL Server reads with a
        // seek and stops after it (Paul White's "superfast DISTINCT")
        public string JobQueuesSql => $@"
WITH q (v) AS (
  SELECT MIN([{ColQueue}]) FROM [{XactJobSchema}].[{XactJobTable}]
  UNION ALL
  SELECT r.v
  FROM (
    SELECT [{ColQueue}] AS v, ROW_NUMBER() OVER (ORDER BY [{ColQueue}]) AS rn
    FROM [{XactJobSchema}].[{XactJobTable}]
    JOIN q ON q.v < [{ColQueue}]
  ) AS r
  WHERE r.rn = 1
)
SELECT v AS [Value] FROM q WHERE v IS NOT NULL
OPTION (MAXRECURSION 0)";

        public async Task AcquireTableLockAsync(DbContext db, string tableSchema, string tableName, CancellationToken cancellationToken)
        {
            var tableLockName = $"[{XactJobSchema}].[{XactJobPeriodicTable}]";

            var result = await db.Database.ExecuteOutputIntAsync(@$"
EXEC @result = sp_getapplock @Resource = '{tableLockName}', @LockMode = 'Exclusive', @LockTimeout = 30000
", cancellationToken)
                .ConfigureAwait(false);

            if (result < 0) throw new Exception($"Failed to acquire lock (LockName='{tableLockName}', Result={result})");
        }

        public Task ReleaseTableLockAsync(DbContext db, string tableSchema, string tableName, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }
}

using Microsoft.EntityFrameworkCore;
using System.Data;

namespace XactJobs.Internal.SqlDialects
{
    internal class SqliteDialect : ISqlDialect
    {
        public string XactJobSchema { get; } = "xact_jobs";
        public string XactJobTable { get; } = "job";
        public string XactJobHistoryTable { get; } = "job_history";
        public string XactJobPeriodicTable { get; } = "job_periodic";

        public string PrimaryKeyPrefix { get; } = "pk";
        public string IndexPrefix { get; } = "ix";

        public string ColId { get; } = "id";
        public string ColCreatedAt { get; } = "created_at";
        public string ColScheduledAt { get; } = "scheduled_at";
        public string ColProcessedAt { get; } = "processed_at";
        public string ColLeasedUntil { get; } = "leased_until";
        public string ColLeaser { get; } = "leaser";
        public string ColTypeName { get; } = "type_name";
        public string ColMethodName { get; } = "method_name";
        public string ColMethodArgs { get; } = "method_args";
        public string ColStatus { get; } = "status";
        public string ColQueue { get; } = "queue";
        public string ColPeriodicJobId { get; } = "periodic_job_id";
        public string ColPeriodicJobVersion { get; } = "periodic_job_version";
        public string ColErrorCount { get; } = "error_count";
        public string ColErrorTime { get; } = "error_time";
        public string ColErrorMessage { get; } = "error_message";
        public string ColErrorStackTrace { get; } = "error_stack_trace";
        public string ColCronExpression { get; } = "cron_expression";
        public string ColUpdatedAt { get; } = "updated_at";
        public string ColIsActive { get; } = "is_active";
        public string ColVersion { get; } = "version";
        public string ColBatchId { get; } = "batch_id";
        public string ColTraceParent { get; } = "trace_parent";
        public string ColState { get; } = "state";
        public string ColTimeZone { get; } = "time_zone";
        public string ColExclusions { get; } = "exclusions";
        public string ColPreviousState { get; } = "previous_state";
        public string ColAwaitsBatchId { get; } = "awaits_batch_id";
        public string ColContinuationCondition { get; } = "continuation_condition";
        public string ColOriginallyScheduledAt { get; } = "originally_scheduled_at";
        public string ColHostsAllowed { get; } = "hosts_allowed";
        public string ColHostsForbidden { get; } = "hosts_forbidden";

        public bool HasSchemaSupport { get; } = false;

        public string DateTimeColumnType { get; } = "DATETIME"; // SQLite stores datetimes as ISO8601 text

        public IsolationLevel? ClaimIsolationLevel { get; } = null;

        public Task<List<XactJob>> ClaimJobsAsync(DbContext db, string? queueName, int maxJobs, Guid leaser, int leaseDurationInSeconds, CancellationToken cancellationToken, string? hostId = null)
        {
            return SqlDialectExtensions.ClaimJobsInOneStatementAsync(db, GetFetchJobsSql(queueName, maxJobs, leaser, leaseDurationInSeconds, hostId), cancellationToken);
        }

        /// <summary>
        /// The leaser as EF writes a Guid on SQLite (uppercase text), so EF's checks of it match: it's a concurrency token. A string, as
        /// the raw statements would otherwise bind it as the ADO provider does, not as EF's mapping.
        /// </summary>
        internal static string LeaserValue(Guid leaser) => leaser.ToString().ToUpperInvariant();

        public (string Sql, object[] Parameters) GetFetchJobsSql(string? queueName, int maxJobs, Guid leaser, int leaseDurationInSeconds, string? hostId = null) => ($@"
WITH cte AS (
  SELECT {ColId}, {ColQueue}, {ColScheduledAt}
  FROM {XactJobSchema}_{XactJobTable}
  WHERE {ColScheduledAt} <= datetime('subsec')
    AND {ColQueue} = {{0}}
    AND ({ColLeasedUntil} IS NULL OR {ColLeasedUntil} < datetime('subsec')){HostsFilter("", 1)}
  ORDER BY {ColScheduledAt}
  LIMIT {{3}}
)
UPDATE {XactJobSchema}_{XactJobTable}
SET {ColLeaser} = {{4}},
    {ColLeasedUntil} = datetime('subsec', '+' || {{5}} || ' seconds')
FROM cte
WHERE
    {XactJobSchema}_{XactJobTable}.{ColId} = cte.{ColId}
    AND {XactJobSchema}_{XactJobTable}.{ColQueue} = cte.{ColQueue}
    AND {XactJobSchema}_{XactJobTable}.{ColScheduledAt} = cte.{ColScheduledAt}
RETURNING *
", [queueName ?? QueueNames.Default, XactJobHosts.Key(hostId), XactJobHosts.Key(hostId), maxJobs, LeaserValue(leaser), leaseDurationInSeconds]);

        // The primary key is just the id on Sqlite (see XactJobEntityConfiguration).
        public Task<List<XactJob>> ClaimContinuationsAsync(DbContext db, string? queueName, int maxJobs, Guid leaser, int leaseDurationInSeconds, DateTime claimedAt, CancellationToken cancellationToken, string? hostId = null)
        {
            return SqlDialectExtensions.ClaimJobsInOneStatementAsync(db, GetFetchContinuationsSql(queueName, maxJobs, leaser, leaseDurationInSeconds, claimedAt, hostId), cancellationToken);
        }

        public (string Sql, object[] Parameters) GetFetchContinuationsSql(string? queueName, int maxJobs, Guid leaser, int leaseDurationInSeconds, DateTime claimedAt, string? hostId = null) => ($@"
WITH cte AS (
  SELECT c.{ColId}
  FROM {XactJobSchema}_{XactJobTable} AS c
  WHERE c.{ColQueue} = {{0}}
    AND c.{ColScheduledAt} = {{1}}
    AND c.{ColAwaitsBatchId} IS NOT NULL
    AND (c.{ColLeasedUntil} IS NULL OR c.{ColLeasedUntil} < datetime('subsec')){HostsFilter("c.", 2)}
    AND NOT EXISTS (SELECT 1 FROM {XactJobSchema}_{XactJobTable} AS b WHERE b.{ColBatchId} = c.{ColAwaitsBatchId})
  ORDER BY c.{ColId}
  LIMIT {{4}}
)
UPDATE {XactJobSchema}_{XactJobTable}
SET {ColLeaser} = {{5}},
    {ColLeasedUntil} = datetime('subsec', '+' || {{6}} || ' seconds'),
    {ColOriginallyScheduledAt} = COALESCE({ColOriginallyScheduledAt}, {{7}})
FROM cte
WHERE {XactJobSchema}_{XactJobTable}.{ColId} = cte.{ColId}
RETURNING *
", [queueName ?? QueueNames.Default, XactJobBase.AwaitingBatchScheduledAt, XactJobHosts.Key(hostId), XactJobHosts.Key(hostId), maxJobs, LeaserValue(leaser), leaseDurationInSeconds, claimedAt]);

        /// <summary>
        /// The jobs the host may run: its key (<see cref="XactJobHosts.Key"/>) is in parameter <paramref name="parameter"/> and the next one.
        /// </summary>
        private string HostsFilter(string prefix, int parameter) => $@"
    AND ({prefix}{ColHostsAllowed} IS NULL OR instr({prefix}{ColHostsAllowed}, {{{parameter}}}) > 0)
    AND ({prefix}{ColHostsForbidden} IS NULL OR instr({prefix}{ColHostsForbidden}, {{{parameter + 1}}}) = 0)";

        public (string Sql, object[] Parameters) GetExtendLeaseSql(Guid leaser, IReadOnlyCollection<XactJob> jobs, int leaseDurationInSeconds)
        {
            List<object> parameters = [leaseDurationInSeconds, LeaserValue(leaser)];

            var jobIds = BuildJobIdList(jobs, parameters);

            return ($@"
UPDATE {XactJobSchema}_{XactJobTable}
SET {ColLeasedUntil} = datetime('subsec', '+' || {{0}} || ' seconds')
WHERE {ColLeaser} = {{1}}
  AND {ColId} IN ({jobIds})
", parameters.ToArray());
        }

        public (string Sql, object[] Parameters) GetClearLeaseSql(Guid leaser, IReadOnlyCollection<XactJob> jobs)
        {
            List<object> parameters = [LeaserValue(leaser)];

            var jobIds = BuildJobIdList(jobs, parameters);

            return ($@"
UPDATE {XactJobSchema}_{XactJobTable}
SET {ColLeaser} = NULL, {ColLeasedUntil} = NULL
WHERE {ColLeaser} = {{0}}
  AND {ColId} IN ({jobIds})
", parameters.ToArray());
        }

        private static string BuildJobIdList(IReadOnlyCollection<XactJob> jobs, List<object> parameters)
        {
            var placeholders = new List<string>(jobs.Count);

            foreach (var job in jobs)
            {
                placeholders.Add($"{{{parameters.Count}}}");
                parameters.Add(job.Id);
            }

            return string.Join(", ", placeholders);
        }

        public string JobQueuesSql => $@"
WITH RECURSIVE q (v) AS (
  SELECT MIN({ColQueue}) FROM {XactJobSchema}_{XactJobTable}
  UNION ALL
  SELECT (SELECT MIN({ColQueue}) FROM {XactJobSchema}_{XactJobTable} WHERE {ColQueue} > q.v)
  FROM q
  WHERE q.v IS NOT NULL
)
SELECT v AS Value FROM q WHERE v IS NOT NULL";

        public Task AcquireTableLockAsync(DbContext db, string tableSchema, string tableName, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        public Task ReleaseTableLockAsync(DbContext db, string tableSchema, string tableName, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }
}


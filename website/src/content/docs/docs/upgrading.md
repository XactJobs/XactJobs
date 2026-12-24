---
title: Upgrading
description: The SQL scripts per version and database, and what to do before and after each upgrade.
---

Schema changes ship as SQL scripts, one per version and database. Existing data is always kept. To upgrade an existing installation, run
the versioned scripts newer than its version, in version order, with the notes below. If you include the XactJobs entities in your
[EF migrations](../getting-started/#or-use-ef-migrations), add a migration instead.

For a new installation, run the install script instead: it creates the same schema as all the versioned scripts.

| Database | v0.1.0 | v0.1.4 | v0.1.5 | v0.2.0 | v0.3.0 | v0.4.0 | v0.5.0 | v0.6.0 | v0.8.0 | v0.9.0 | v1.0.0 |
|---|---|---|---|---|---|---|---|---|---|---|---|
| SQL Server | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.1.0/xact-jobs-sqlserver-v0.1.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.1.4/xact-jobs-sqlserver-v0.1.4.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.1.5/xact-jobs-sqlserver-v0.1.5.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.2.0/xact-jobs-sqlserver-v0.2.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.3.0/xact-jobs-sqlserver-v0.3.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.4.0/xact-jobs-sqlserver-v0.4.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.5.0/xact-jobs-sqlserver-v0.5.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.6.0/xact-jobs-sqlserver-v0.6.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.8.0/xact-jobs-sqlserver-v0.8.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.9.0/xact-jobs-sqlserver-v0.9.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v1.0.0/xact-jobs-sqlserver-v1.0.0.sql) |
| PostgreSQL | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.1.0/xact-jobs-postgresql-v0.1.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.1.4/xact-jobs-postgresql-v0.1.4.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.1.5/xact-jobs-postgresql-v0.1.5.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.2.0/xact-jobs-postgresql-v0.2.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.3.0/xact-jobs-postgresql-v0.3.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.4.0/xact-jobs-postgresql-v0.4.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.5.0/xact-jobs-postgresql-v0.5.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.6.0/xact-jobs-postgresql-v0.6.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.8.0/xact-jobs-postgresql-v0.8.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.9.0/xact-jobs-postgresql-v0.9.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v1.0.0/xact-jobs-postgresql-v1.0.0.sql) |
| MySQL | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.1.0/xact-jobs-mysql-v0.1.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.1.4/xact-jobs-mysql-v0.1.4.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.1.5/xact-jobs-mysql-v0.1.5.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.2.0/xact-jobs-mysql-v0.2.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.3.0/xact-jobs-mysql-v0.3.0.sql) | none | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.5.0/xact-jobs-mysql-v0.5.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.6.0/xact-jobs-mysql-v0.6.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.8.0/xact-jobs-mysql-v0.8.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.9.0/xact-jobs-mysql-v0.9.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v1.0.0/xact-jobs-mysql-v1.0.0.sql) |
| Oracle | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.1.0/xact-jobs-oracle-v0.1.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.1.4/xact-jobs-oracle-v0.1.4.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.1.5/xact-jobs-oracle-v0.1.5.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.2.0/xact-jobs-oracle-v0.2.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.3.0/xact-jobs-oracle-v0.3.0.sql) | none | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.5.0/xact-jobs-oracle-v0.5.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.6.0/xact-jobs-oracle-v0.6.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.8.0/xact-jobs-oracle-v0.8.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.9.0/xact-jobs-oracle-v0.9.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v1.0.0/xact-jobs-oracle-v1.0.0.sql) |
| SQLite | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.1.0/xact-jobs-sqlite-v0.1.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.1.4/xact-jobs-sqlite-v0.1.4.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.1.5/xact-jobs-sqlite-v0.1.5.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.2.0/xact-jobs-sqlite-v0.2.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.3.0/xact-jobs-sqlite-v0.3.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.4.0/xact-jobs-sqlite-v0.4.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.5.0/xact-jobs-sqlite-v0.5.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.6.0/xact-jobs-sqlite-v0.6.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.8.0/xact-jobs-sqlite-v0.8.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v0.9.0/xact-jobs-sqlite-v0.9.0.sql) | [script](https://github.com/XactJobs/XactJobs/blob/main/sql/v1.0.0/xact-jobs-sqlite-v1.0.0.sql) |

On SQL Server, run the scripts with `QUOTED_IDENTIFIER` and `ANSI_NULLS` on, which are SqlClient's and SSMS's defaults (`sqlcmd` needs `-I`).

## Versions

From 1.0, XactJobs follows [semantic versioning](https://semver.org/):

- **Patch versions** (1.0.x) fix bugs.
- **Minor versions** (1.x) add features, and support for new .NET and EF Core versions. Code that compiles against an earlier 1.x
  version compiles against them. A schema change comes with its script.
- **Major versions** may break the API, with what to change listed here. Jobs already in your database keep running: the way a job is
  stored never changes.

The public API is the public types and members of `XactJobs` and `XactJobs.UI`. Each package lists it in its `PublicAPI.Shipped.txt`
(released) and `PublicAPI.Unshipped.txt` (changed since the last release), and a build fails if the code doesn't match them, so every
change to the API shows in its pull request. Each package is also compared with the previous release when it's built: a removed or
changed API fails the build, unless it's an intended break listed with the project. Log messages and metric names don't change in a minor version either.

Before 1.0, the API could change between minor versions (0.x). Those changes are in the notes below and in the
[release notes](https://github.com/XactJobs/XactJobs/releases).

## v1.0.0

Run the script first: it adds the columns for the [hosts](../queues-and-polling/#hosts) a job may run on, or not, to the job, history
and periodic tables. Give jobs hosts (`OnHosts`, `NotOnHosts`) only once all the workers run v1.0.0: a worker of an older version
ignores them, and claims the jobs on any host. If you ran the script for 1.0.0-rc7, don't run it again: it's the same one.

Types that were public by mistake are internal: the SQL dialects (`XactJobs.Internal.SqlDialects`), the entity
configurations (`XactJobs.EntityConfigurations.XactJob*EntityConfiguration`; `ApplyXactJobsConfigurations` applies them), the cron
scheduler's base class (`XactJobs.DependencyInjection.XactJobsCronScheduler<TDbContext>`), the expression compiler copied from ASP.NET
MVC (`Microsoft.Web.Mvc.CachedExpressionCompiler`) and `XactJobs.Annotations.InstantHandleAttribute`. None of them is needed to use
XactJobs.

A job's method is found by the signature it was stored with only. Before, a job whose signature didn't match ran the only method with
its name and parameter count: the jobs stored before 0.1.7, which have no signature, and the jobs whose method's parameter types
changed since. Such jobs aren't found now, and fail once the 24 hours below have passed. Before upgrading, let them run, or delete them; find them with
`method_name NOT LIKE '%(%'` in the job table, and in the periodic job table, where `JobEnsurePeriodic` or `WithPeriodicJob` with
the same method replaces them. The one exception is a method that only adds parameters with default values after the stored ones,
which runs with the defaults (see [Changing a job](../jobs/#changing-a-job)).

On .NET 8, XactJobs uses EF Core 8, not 9 as before, so an app on .NET 8 can stay on EF Core 8. An app on .NET 8 that uses EF Core 9
has to go back to EF Core 8, or move to .NET 9: NuGet reports it with an error (NU1107) or a warning
(NU1608), and XactJobs would fail at runtime.
Upgrade `XactJobs` and `XactJobs.UI` together: an older `XactJobs.UI` on .NET 8 needs EF Core 9, and NuGet doesn't report it.

A worker that doesn't have a job's type or method puts the job back for another node, for 24 hours, instead of failing it: see
[Rolling deployments](../jobs/#rolling-deployments).

**A job's `SaveChanges` without a transaction throws, by default** (`WithSaveOutsideTransaction`, which was `Warn`): nothing is saved,
and the job fails and is retried. Such a save commits at once, so it happens again when the job runs again, and it isn't undone if the
job fails: see [the save check](../unit-of-work/#the-save-check). Before upgrading, look for the warning `called SaveChanges outside a
transaction` in your logs, and leave those saves to the worker, or open a transaction in the job. To keep the old behavior while you do,
set `options.WithSaveOutsideTransaction(XactJobSaveCheck.Warn)`.

**`QuickPoll<TDbContext>` is removed.** It notified the workers too early under an ambient `TransactionScope` (`SaveChangesAndNotify`
saw no EF transaction, and notified before the scope committed), and it skipped the notification silently when the commit didn't go
through its `CommitAndNotify`, or the jobs weren't enqueued through it. Enqueue on the `DbContext` as usual, commit however you commit,
then call the singleton `XactJobsNotifier` (see [Waking the workers](../queues-and-polling/#waking-the-workers)):

```csharp
// before
quickPoll.JobEnqueue(() => Console.WriteLine("now"));
await quickPoll.SaveChangesAndNotifyAsync(cancellationToken);

// now
dbContext.JobEnqueue(() => Console.WriteLine("now"));
await dbContext.SaveChangesAsync(cancellationToken);   // or your transaction's commit, or the TransactionScope's
await notifier.NotifyAsync(cancellationToken: cancellationToken);
```

Call it only after enqueuing jobs that should run now, with their queue (`NotifyAsync(queue)`, or `NotifyAsync(queues)` for several).
`QuickPollChannels` and `QuickPollChannel` are internal: `XactJobsNotifier` wakes the workers, and a `XactJobsNotificationListener`
wakes them for signals from other processes (see [Low latency across processes](../queues-and-polling/#low-latency-across-processes)).
`XactJobsUIService`'s constructor takes the `XactJobsNotifier` in their place, so the dashboard's *Run now*, *Retry* and *Trigger* also
signal other processes, with a notifier that does.

The first worker of a queue starts after a random part of the step between its workers (the polling interval divided by them), so that
replicas started together don't poll at the same times. The workers of a process stay one step apart.

The dashboard reads less of large tables (see [Dashboard](../dashboard/#pages-and-actions)), which changes its API, and
`IXactJobsUIService` for code that calls it:

- The scheduled jobs of all the queues are listed queue by queue, not by time: `/jobs` and `GetScheduledJobsAsync` (which takes the queue first, null for all of them) read the job table in its primary key's order. `/queues` lists the queues.
- The history and the finished batches are in a period, read a page at a time from the last row seen: `/history` takes `from`, `to`
  and `cursor` instead of `page`, and returns `newerCursor` and `olderCursor` instead of page numbers (`GetHistoryAsync` returns a
  `CursorPageDto`).
- `/batches?state=` is `/batches/active` and `/batches/finished`, and `GetBatchesAsync` is `GetActiveBatchesAsync` and
  `GetFinishedBatchesAsync`.
- The counts stop at 10,000 (`IsTotalCountCapped`).
- `GetScheduledJobsAsync`, `GetHistoryAsync` and `GetPeriodicJobsAsync` take a `search` (null for none), as the API's lists do.

## v0.9.0

Run the script first: it adds the column for the exclusions of periodic jobs (see [Exclusions](../periodic-jobs/#exclusions)). Give a
periodic job exclusions only once all the workers run v0.9.0: a worker of an older version ignores them, and runs the excluded times.

`IRetryStrategy.GetRetryTimeUtc` gets the attempt's exception, as a third parameter: add it to your own strategies
(`GetRetryTimeUtc(XactJob job, int newErrorCount, Exception exception)`).

Cron expressions take `L`, `LW`, `nW`, `dayL` and `day#n` in the day fields (see [Cron expressions](../periodic-jobs/#cron-expressions)).
Use them only once all the workers run v0.9.0. A worker of an older version that claims a run of such a periodic job runs it, then
fails to schedule its next run: the run counts as failed and is retried, so the job runs again and again, until all the workers are
upgraded.

`DefaultRetryStrategy` counts retries instead of attempts, so that the number matches its list of waits: `maxAttempts: 5` is now
`maxRetries: 4`, and its property `MaxAttempts` is `MaxRetries`. A positional argument still compiles, with the new meaning: check
`new DefaultRetryStrategy(1)`, which was one attempt (no retries), and is now one retry. The default is now 10 retries (11 attempts, one more than before), the last one an hour after the 10th attempt. It refuses negative retries and
waits, and uses its default waits when given none (before, it failed recording the first retry, and the job ran again only when its lease
expired).

## v0.8.0

Run the script first: it adds the column for the time zone of a periodic job's schedule (see [Time zones](../periodic-jobs/#time-zones)).
Give a schedule a time zone only once all the workers run v0.8.0: a worker of an older version schedules the next run in UTC.

The methods that take a cron expression (`JobEnsurePeriodic`, `JobEnsurePeriodicAsync`, `WithPeriodicJob`) take an `XactCronSchedule`
instead, and a cron expression converts to it, so the calls compile as before. Rebuild the projects that call them, and rename a named
argument `cronExpression:` to `schedule:`. `XactJobsOptions.PeriodicJobs` has the schedule in place of the cron expression:
`(JobExpression, Schedule)`.

## v0.6.0

Run the script first: it adds the columns for the state of periodic jobs (see [State between runs](../periodic-jobs/#state-between-runs)),
which v0.6.0 writes, in the history on every attempt. A worker of an older version runs the jobs without their state, and leaves the
history's state columns empty.

v0.6.0 also keeps a job's id across its retries and the dashboard's *Run now* (the row moves to its new time, instead of being replaced by
a new one), so the history has a row per attempt with the same id. On SQLite, the script copies the history into a table whose primary key
is the id and the time it was processed, as on the other databases: without it, the second attempt of a job can't be recorded.

The script also adds a unique index on the periodic job and its version in the job table, so a periodic job has at most one pending run
of each version (see [One pending run](../periodic-jobs/#one-pending-run)). It replaces the index of the periodic job column. Runs from before v0.1.4, without a
version, get version 1, which is how XactJobs reads them. If a periodic job already has two pending runs of one version, creating the
index fails: run the script so that it stops at the first error, delete the extra runs (the script has the query that finds them), and run
it again. On MySQL, which has no filtered indexes, it's a full index, and the script changes the column from `longtext`, which can't be
indexed, to `varchar(255)`, the type of the periodic job's id: that copies the job table.

## v0.5.0

Run the script first: it adds a column for the trace that enqueued a job (see [Metrics, traces and logs](../observability/#traces)),
which v0.5.0 writes. A worker of an older version leaves it empty in the retries and the history.

## v0.4.0

The script can run before or after the workers are upgraded. On PostgreSQL, SQL Server and SQLite, it rebuilds the indexes of the batch
columns, in the job table and the history, so that they hold only the rows of batches and continuations: the other jobs' inserts and
deletes don't write to them. There's no script for MySQL, which has no filtered indexes, nor for Oracle, whose indexes already leave out
those rows.

## v0.3.0

Run the script first: it adds the column for the time a job was originally scheduled for, which v0.3.0 needs. Then upgrade the workers.
A worker of an older version that retries a job leaves the column empty, so that retry sees its own retry time as
`XactJobContext.OriginallyScheduledAt`.

- On SQLite, the script also adds an index on the queue and the scheduled time, for picking up due jobs: without it, every poll reads and
  sorts the whole job table.
- Except on MySQL, it also adds an index of the periodic job column, with only the runs of periodic jobs, so that pausing a periodic job,
  resuming it, the reconciliation and the dashboard's Periodic page don't read the whole table.
- On SQL Server it changes the column from `nvarchar(max)`, which can't be indexed, to `nvarchar(450)`, the type of the periodic job's
  id, and it's a filtered index: creating it, and writing to the table, needs `QUOTED_IDENTIFIER` and `ANSI_NULLS` on, which are
  SqlClient's defaults (`sqlcmd` needs `-I`).
- The dashboard's API identifies a pending job by its primary key now: see [API](../dashboard/#api).

## v0.2.0

Run the script first: it adds the columns for batches and continuations, which v0.2.0 needs. Start using batches and continuations only
once all the workers run v0.2.0: a worker of an older version that retries a job of a batch removes the job from its batch, so the batch's
continuations could start too early.

## v0.1.5

Upgrade all the workers first and then run the script, because it drops an index that older versions need.

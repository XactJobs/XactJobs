---
title: Databases
description: Notes per database, from versions and providers to isolation levels, PostgreSQL autovacuum, Oracle 12c+, and several apps in one database.
---

XactJobs supports SQL Server, PostgreSQL, MySQL, Oracle and SQLite, with the EF Core version of your .NET: EF Core 8 on
.NET 8, 9 on .NET 9, 10 on .NET 10, and 11 on .NET 11. Your database provider has to support that version. On .NET 11, MySQL and Oracle have no EF Core 11 provider yet (MySQL's official provider only has a preview, built against an EF Core 11 preview): use .NET 10 for them until their providers support EF Core 11. The core is tested on all five databases, with an integration test suite running against
each one (SQLite in-process, the others in containers).

| Database | XactJobs' tables | Install script |
|---|---|---|
| SQL Server | `[XactJobs].[Job]`, `[XactJobs].[JobHistory]`, `[XactJobs].[JobPeriodic]` | [xact-jobs-sqlserver.sql](https://github.com/XactJobs/XactJobs/blob/main/sql/install/xact-jobs-sqlserver.sql) |
| PostgreSQL | `xact_jobs.job`, `xact_jobs.job_history`, `xact_jobs.job_periodic` | [xact-jobs-postgresql.sql](https://github.com/XactJobs/XactJobs/blob/main/sql/install/xact-jobs-postgresql.sql) |
| MySQL | `xact_jobs_job`, `xact_jobs_job_history`, `xact_jobs_job_periodic` | [xact-jobs-mysql.sql](https://github.com/XactJobs/XactJobs/blob/main/sql/install/xact-jobs-mysql.sql) |
| Oracle | `XACT_JOBS_JOB`, `XACT_JOBS_JOB_HISTORY`, `XACT_JOBS_JOB_PERIODIC` | [xact-jobs-oracle.sql](https://github.com/XactJobs/XactJobs/blob/main/sql/install/xact-jobs-oracle.sql) |
| SQLite | `xact_jobs_job`, `xact_jobs_job_history`, `xact_jobs_job_periodic` | [xact-jobs-sqlite.sql](https://github.com/XactJobs/XactJobs/blob/main/sql/install/xact-jobs-sqlite.sql) |

## SQL Server

Run the scripts with `QUOTED_IDENTIFIER` and `ANSI_NULLS` on, which are SqlClient's and SSMS's defaults (`sqlcmd` needs `-I`): the job
table has a filtered index. Writing to the table needs them on as well.

SqlClient's connection pool doesn't reset a connection's isolation level: a connection your app left at `SERIALIZABLE` or `SNAPSHOT`
(with `SET TRANSACTION ISOLATION LEVEL`, or a transaction started with that level) keeps it when it's used again. XactJobs' claims
and transactions set `READ COMMITTED`, so they work on such connections. A job's code runs on your `DbContext`, at the level
its connection has, like the rest of your app: set the level your code needs, or keep the connections of other levels in a pool of their
own (a connection string that differs, such as another `Application Name`).

## PostgreSQL

The job table is a high-churn queue: every job inserts, updates and deletes a row. Aggressive autovacuum settings for this table are
recommended, for example:

```sql
ALTER TABLE xact_jobs.job SET (
  autovacuum_vacuum_scale_factor = 0,
  autovacuum_vacuum_threshold = 1000,
  autovacuum_vacuum_cost_limit = 2000
);
```

Long-running transactions **anywhere in the cluster** hold back the cleanup of dead rows, not just the ones using this table. Dead rows
pile up meanwhile, which slows down fetching jobs.

## MySQL

XactJobs needs **MySQL 8.0 or later**, because picking up jobs uses `SKIP LOCKED` and `FOR UPDATE OF`. MariaDB isn't supported: it doesn't
support `FOR UPDATE OF`, and only supports `SKIP LOCKED` from 10.6.

The workers pick up jobs at `READ COMMITTED`, not at InnoDB's default `REPEATABLE READ`. At `REPEATABLE READ`, the query that picks up jobs
would keep the running jobs it scans locked, and the gaps between rows too, so finished jobs couldn't be deleted, and new jobs (`JobEnqueue`
and `SaveChanges`) couldn't be saved until that query commits. Only that query uses it: your own transactions, and the jobs, keep their
isolation level.

The provider depends on the version of .NET:

| .NET | MySQL provider |
|---|---|
| .NET 8 | `Pomelo.EntityFrameworkCore.MySql` or `MySql.EntityFrameworkCore` |
| .NET 9 | `Pomelo.EntityFrameworkCore.MySql` or `MySql.EntityFrameworkCore` |
| .NET 10 | `MySql.EntityFrameworkCore` |
| .NET 11 | none yet: `MySql.EntityFrameworkCore` only has a preview for EF Core 11 |

Use the provider's version for your EF Core (8.0.x on .NET 8). Pomelo doesn't support EF Core 10 or 11 yet: it builds with them, but fails at runtime.

**With the official provider (`MySql.EntityFrameworkCore`), `SaveChanges` doesn't start a transaction on its own.** If a statement fails,
the ones before it stay committed. This can break the main promise of XactJobs in your own code: for example, a job can be saved without
the business data it belongs to.

To make your saves all-or-nothing, either use a transaction, as in [Transactions](../scheduling/#transactions), or set this on your `DbContext`:

```csharp
public class UserDbContext : DbContext
{
    public UserDbContext(DbContextOptions<UserDbContext> options) : base(options)
    {
        Database.AutoTransactionBehavior = AutoTransactionBehavior.Always;
    }
}
```

The workers already do this for their own saves, so running jobs are not affected. Pomelo starts a transaction when a save has more than one statement.

## Oracle

XactJobs needs **Oracle 12c or later**. Jobs are picked up by one PL/SQL block, which returns them with `DBMS_SQL.RETURN_RESULT`.

Jobs are picked up oldest first. The block locks the due jobs with `FOR UPDATE SKIP LOCKED`, fetches only as many as the worker has free
slots, and leases them. Oracle locks a row only when it's fetched, so workers that poll at once each get different jobs from a backlog.
`ROWNUM` can't be used to limit the rows, because it's applied before locked rows are skipped: all the workers would try the same first
rows, and all but one would get none.

Picking up jobs reads the table's primary key in order (with an index hint), so it doesn't sort the whole backlog, even if Oracle cached a
plan from when the table was nearly empty.

## SQLite

On SQLite the primary key of the job table is only the id, so picking up jobs uses an index on the queue and the scheduled time. Without it,
every poll would read and sort the whole job table. The install script creates it; for an existing installation, the v0.3.0 script adds it.

A job enqueued to run now and [notified](../queues-and-polling/#waking-the-workers) within the same millisecond as the poll can wait for
the next regular poll.

## Several apps in one database

On PostgreSQL and SQL Server, XactJobs' tables are in their own schema: `xact_jobs` on PostgreSQL, `XactJobs` on SQL Server. Apps that
share a database each need their own tables, or their workers would run each other's jobs. Give each app a schema of its own:

```csharp
modelBuilder.ApplyXactJobsConfigurations(Database.ProviderName, schema: "app_b");
```

The workers take the schema from the model. With the SQL scripts, replace `xact_jobs` (or `XactJobs`) with your schema before you run
them; EF migrations use it on their own. On PostgreSQL the name must be lowercase.

On MySQL, Oracle and SQLite there's no schema option: give each app its own database (on Oracle, its own user), which already has its own tables.

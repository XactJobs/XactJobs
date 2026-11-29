// Copyright (c) 2025 XactJobs
// Licensed under the MIT License. See LICENSE in the repository root.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using XactJobs.Internal;
using XactJobs.Internal.SqlDialects;

namespace XactJobs.EntityConfigurations
{
    internal class XactJobEntityConfiguration : IEntityTypeConfiguration<XactJob>
    {
        private readonly ISqlDialect _sqlDialect;
        private readonly bool _includeInMigrations;
        private readonly bool _isOfficialMySqlProvider;

        /// <param name="schema">The schema of XactJobs' tables, or null for the default (PostgreSQL and SQL Server only).</param>
        public XactJobEntityConfiguration(string? providerName, bool includeInMigrations = false, string? schema = null)
        {
            _sqlDialect = providerName.ToSqlDialect(schema);
            _isOfficialMySqlProvider = providerName == "MySql.EntityFrameworkCore";
            _includeInMigrations = includeInMigrations;
        }

        public void Configure(EntityTypeBuilder<XactJob> builder)
        {
            builder.Metadata.SetIsTableExcludedFromMigrations(!_includeInMigrations);

            if (_sqlDialect.HasSchemaSupport)
            {
                builder.ToTable(_sqlDialect.XactJobTable, _sqlDialect.XactJobSchema);
            }
            else
            {
                builder.ToTable($"{_sqlDialect.XactJobSchema}_{_sqlDialect.XactJobTable}");
            }

            if (_sqlDialect is SqliteDialect)
            {
                // Sqlite only supports autoincrement for INTEGER PRIMARY KEY
                builder.HasKey(x => x.Id)
                    .HasName($"{_sqlDialect.PrimaryKeyPrefix}_{_sqlDialect.XactJobTable}");

                // the claims look for a queue's due jobs, oldest first: the other databases use their primary key for it,
                // without this index every claim would read and sort the whole table
                builder.HasIndex(x => new { x.Queue, x.ScheduledAt })
                    .HasDatabaseName($"{_sqlDialect.IndexPrefix}_{_sqlDialect.XactJobTable}_{_sqlDialect.ColQueue}_{_sqlDialect.ColScheduledAt}");
            }
            else
            {
                builder.HasKey(x => new { x.Queue, x.ScheduledAt, x.Id })
                    .HasName($"{_sqlDialect.PrimaryKeyPrefix}_{_sqlDialect.XactJobTable}");
            }

            builder.Property(x => x.Id).HasColumnName(_sqlDialect.ColId)
                .ValueGeneratedOnAdd();

            builder.Property(x => x.LeasedUntil).HasColumnName(_sqlDialect.ColLeasedUntil)
                .HasColumnType(_sqlDialect.DateTimeColumnType);

            builder.Property(x => x.ScheduledAt).HasColumnName(_sqlDialect.ColScheduledAt)
                .HasColumnType(_sqlDialect.DateTimeColumnType);

            // a concurrency token: deleting a job row also checks the leaser the row was read (or claimed) with, so a worker whose lease
            // expired, or was cleared, can't settle a job that another worker claimed since, and the app can't delete a run claimed
            // after it read it
            builder.Property(x => x.Leaser).HasColumnName(_sqlDialect.ColLeaser)
                .IsConcurrencyToken();

            builder.Property(x => x.TypeName).HasColumnName(_sqlDialect.ColTypeName);
            builder.Property(x => x.MethodName).HasColumnName(_sqlDialect.ColMethodName);
            builder.Property(x => x.MethodArgs).HasColumnName(_sqlDialect.ColMethodArgs);

            builder.Property(x => x.Queue).HasColumnName(_sqlDialect.ColQueue)
                .HasMaxLength(50); // to limit the max clustered index size

            builder.Property(x => x.PeriodicJobId).HasColumnName(_sqlDialect.ColPeriodicJobId);
            builder.Property(x => x.CronExpression).HasColumnName(_sqlDialect.ColCronExpression);
            builder.Property(x => x.PeriodicJobVersion).HasColumnName(_sqlDialect.ColPeriodicJobVersion);

            builder.Property(x => x.ErrorCount).HasColumnName(_sqlDialect.ColErrorCount);

            builder.Property(x => x.BatchId).HasColumnName(_sqlDialect.ColBatchId);
            builder.Property(x => x.AwaitsBatchId).HasColumnName(_sqlDialect.ColAwaitsBatchId);
            builder.Property(x => x.ContinuationCondition).HasColumnName(_sqlDialect.ColContinuationCondition);

            builder.Property(x => x.OriginallyScheduledAt).HasColumnName(_sqlDialect.ColOriginallyScheduledAt)
                .HasColumnType(_sqlDialect.DateTimeColumnType);

            builder.Property(x => x.TraceParent).HasColumnName(_sqlDialect.ColTraceParent);

            // not indexed: the claims read them only on the rows they find by the primary key
            builder.Property(x => x.HostsAllowed).HasColumnName(_sqlDialect.ColHostsAllowed)
                .HasMaxLength(XactJobHosts.MaxListLength);
            builder.Property(x => x.HostsForbidden).HasColumnName(_sqlDialect.ColHostsForbidden)
                .HasMaxLength(XactJobHosts.MaxListLength);

            // to check if a batch has jobs left. Only the jobs of batches
            builder.HasIndex(x => x.BatchId)
                .HasDatabaseName($"{_sqlDialect.IndexPrefix}_{_sqlDialect.XactJobTable}_{_sqlDialect.ColBatchId}")
                .WhereNotNull(_sqlDialect, _sqlDialect.ColBatchId);

            // to find the continuations of a batch. Only the continuations
            builder.HasIndex(x => x.AwaitsBatchId)
                .HasDatabaseName($"{_sqlDialect.IndexPrefix}_{_sqlDialect.XactJobTable}_{_sqlDialect.ColAwaitsBatchId}")
                .WhereNotNull(_sqlDialect, _sqlDialect.ColAwaitsBatchId);

            ConfigurePeriodicJobIndex(builder);

            if (_isOfficialMySqlProvider)
            {
                // MySQL requires a key starting with an auto increment column, and it's not the first one of the primary key.
                // Pomelo adds this key on its own, and the SQL scripts have it too. It has to be part of CREATE TABLE, so it can't be an index.
                builder.HasAlternateKey(x => x.Id).HasName(_sqlDialect.ColId);
            }

            if (_sqlDialect is PostgreSqlDialect)
            {
                // Free space on each page, so that lease updates can be HOT updates.
                // This is the annotation behind Npgsql's HasFillFactor (this library doesn't reference Npgsql).
                builder.HasAnnotation("Npgsql:StorageParameter:fillfactor", 70);
            }
        }

        /// <summary>
        /// One pending run per periodic job and version: a second one fails to save with a unique key violation (e.g. two resumes at
        /// the same time), instead of running the job twice. It also finds the runs of a periodic job (e.g. when it's paused, or ensured
        /// at start) without reading the whole table.
        /// Filtered to the rows of periodic jobs where the database can, so the other jobs' inserts and deletes don't write to it.
        /// Oracle leaves out the rows where all its columns are null on its own. MySQL has no filtered indexes: there it's a full one,
        /// written by every job, on a column that has to be a varchar to be indexed.
        /// </summary>
        private void ConfigurePeriodicJobIndex(EntityTypeBuilder<XactJob> builder)
        {
            if (_sqlDialect is MySqlDialect)
            {
                builder.Property(x => x.PeriodicJobId).HasMaxLength(PeriodicJobIdMaxLengthMySql);
            }

            builder.HasIndex(x => new { x.PeriodicJobId, x.PeriodicJobVersion })
                .IsUnique()
                .HasDatabaseName($"{_sqlDialect.IndexPrefix}_{_sqlDialect.XactJobTable}_{_sqlDialect.ColPeriodicJobId}_{_sqlDialect.ColVersion}")
                .WhereNotNull(_sqlDialect, _sqlDialect.ColPeriodicJobId);
        }

        /// <summary>
        /// The length of the periodic table's id on MySQL (a string key is a varchar(255)).
        /// </summary>
        private const int PeriodicJobIdMaxLengthMySql = 255;
    }
}

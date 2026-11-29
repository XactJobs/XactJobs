// Copyright (c) 2025 XactJobs
// Licensed under the MIT License. See LICENSE in the repository root.

using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;
using XactJobs.Annotations;

namespace XactJobs
{
    public class XactJobsOptionsBuilderBase<TDbContext, TOptions, TBuilder>
        where TDbContext : DbContext
        where TOptions: XactJobsOptionsBase<TDbContext>, new()
        where TBuilder: XactJobsOptionsBuilderBase<TDbContext, TOptions, TBuilder>
    {
        public TOptions Options { get; private set; } = new();

        public TBuilder WithMaxDegreeOfParallelism(int maxDegreeOfParallelism)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxDegreeOfParallelism, 1);

            Options.MaxDegreeOfParallelism = maxDegreeOfParallelism;
            return (this as TBuilder)!;
        }

        /// <summary>
        /// The most jobs a worker claims and holds at a time, running <see cref="XactJobsOptionsBase{TDbContext}.MaxDegreeOfParallelism"/>
        /// of them at once. Default: twice MaxDegreeOfParallelism, so each slot has a job waiting for it. At or below MaxDegreeOfParallelism,
        /// a worker only claims jobs it can start immediately. A larger batch means fewer claims, but the jobs a worker holds wait for its
        /// free slots, also when another worker is idle.
        /// </summary>
        public TBuilder WithBatchSize(int batchSize)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

            Options.BatchSize = batchSize;
            return (this as TBuilder)!;
        }

        public TBuilder WithWorkerCount(int workerCount)
        {
            Options.WorkerCount = workerCount;
            return (this as TBuilder)!;
        }

        public TBuilder WithPollingInterval(int intervalInSeconds)
        {
            Options.PollingIntervalInSeconds = intervalInSeconds;
            return (this as TBuilder)!;
        }

        public TBuilder WithLeaseDuration(int durationInSeconds)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(durationInSeconds, 1);

            Options.LeaseDurationInSeconds = durationInSeconds;
            return (this as TBuilder)!;
        }

        public TBuilder WithShutdownTimeout(int timeoutInSeconds)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(timeoutInSeconds);

            Options.ShutdownTimeoutInSeconds = timeoutInSeconds;
            return (this as TBuilder)!;
        }

        public TBuilder WithRetryStrategy(IRetryStrategy retryStrategy)
        {
            Options.RetryStrategy = retryStrategy;
            return (this as TBuilder)!;
        }

        public TBuilder WithPeriodicJob([InstantHandle] Expression<Action> jobExpression, string id, XactCronSchedule schedule)
        {
            Options.PeriodicJobs[id] = (jobExpression, schedule);
            return (this as TBuilder)!;
        }

        public TBuilder WithPeriodicJob<T>( [InstantHandle] Expression<Action<T>> jobExpression, string id, XactCronSchedule schedule)
        {
            Options.PeriodicJobs[id] = (jobExpression, schedule);
            return (this as TBuilder)!;
        }

        public TBuilder WithPeriodicJob([InstantHandle] Expression<Func<Task>> jobExpression, string id, XactCronSchedule schedule)
        {
            Options.PeriodicJobs[id] = (jobExpression, schedule);
            return (this as TBuilder)!;
        }

        public TBuilder WithPeriodicJob<T>([InstantHandle] Expression<Func<T, Task>> jobExpression, string id, XactCronSchedule schedule)
        {
            Options.PeriodicJobs[id] = (jobExpression, schedule);
            return (this as TBuilder)!;
        }
    }

    public class XactJobsQueueOptionsBuilder<TDbContext>: XactJobsOptionsBuilderBase<TDbContext, XactJobsOptionsBase<TDbContext>, XactJobsQueueOptionsBuilder<TDbContext>>
        where TDbContext : DbContext
    {
    }
    
    public class XactJobsOptionsBuilder<TDbContext>: XactJobsOptionsBuilderBase<TDbContext, XactJobsOptions<TDbContext>, XactJobsOptionsBuilder<TDbContext>>
        where TDbContext : DbContext
    {
        /// <summary>
        /// Deletes the history older than this many days, every hour, with a periodic job (xj_history_cleanup). By default the history is
        /// kept. Set it the same on every node: a node without it removes the cleanup job.
        /// </summary>
        public XactJobsOptionsBuilder<TDbContext> WithHistoryRetentionPeriodInDays(int days)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);

            Options.HistoryRetentionPeriodInDays = days;
            return this;
        }

        public XactJobsOptionsBuilder<TDbContext> WithPeriodicJobReconciliationInterval(int intervalInSeconds)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(intervalInSeconds, 1);

            Options.PeriodicJobReconciliationIntervalInSeconds = intervalInSeconds;
            return this;
        }

        /// <summary>
        /// Adds the methods of the assembly with <see cref="XactPeriodicJobAttribute"/> as periodic jobs, in the default queue or the
        /// attribute's queue. They're checked when the services are added (<c>AddXactJobs</c>), which throws with all the problems found:
        /// a method that can't be a job, an invalid cron expression, an id used twice (also with <c>WithPeriodicJob</c>), a queue that
        /// isn't configured.
        /// </summary>
        public XactJobsOptionsBuilder<TDbContext> WithPeriodicJobsFromAssembly(System.Reflection.Assembly assembly)
        {
            ArgumentNullException.ThrowIfNull(assembly);

            Options.PeriodicJobAssemblies.Add(assembly);
            return this;
        }

        /// <summary>
        /// <see cref="WithPeriodicJobsFromAssembly"/> with the assembly of <typeparamref name="T"/>.
        /// </summary>
        public XactJobsOptionsBuilder<TDbContext> WithPeriodicJobsFromAssemblyOf<T>() => WithPeriodicJobsFromAssembly(typeof(T).Assembly);

        /// <summary>
        /// What the worker does when a job calls <c>SaveChanges</c> on its scoped <typeparamref name="TDbContext"/> outside a transaction:
        /// throw (the default, so nothing is saved and the job is retried), warn, or ignore it. Applies to all the queues.
        /// </summary>
        public XactJobsOptionsBuilder<TDbContext> WithSaveOutsideTransaction(XactJobSaveCheck check)
        {
            if (!Enum.IsDefined(check)) throw new ArgumentOutOfRangeException(nameof(check), check, null);

            Options.SaveOutsideTransaction = check;
            return this;
        }

        /// <summary>
        /// Also tags the jobs' metrics (attempts, duration, start delay) with the job's type and method, as <c>xactjobs.job.type</c>
        /// and <c>xactjobs.job.method</c>. Off by default: it makes one series per job method instead of per queue. Applies to all
        /// the queues.
        /// </summary>
        public XactJobsOptionsBuilder<TDbContext> WithJobTagsInMetrics(bool enabled = true)
        {
            Options.JobTagsInMetrics = enabled;
            return this;
        }

        /// <summary>
        /// Runs <typeparamref name="TFilter"/> around every job, inside the filters added before it: see <see cref="IXactJobFilter"/>.
        /// It's registered as a scoped service, resolved from each job's scope. Applies to all the queues.
        /// </summary>
        public XactJobsOptionsBuilder<TDbContext> WithJobFilter<TFilter>() where TFilter : class, IXactJobFilter
        {
            if (!Options.JobFilters.Contains(typeof(TFilter)))
            {
                Options.JobFilters.Add(typeof(TFilter));
            }

            return this;
        }

        /// <summary>
        /// Tells <typeparamref name="THandler"/> when a job has failed for good: see <see cref="IXactJobFailureHandler"/>. It's
        /// registered as a scoped service. Applies to all the queues.
        /// </summary>
        public XactJobsOptionsBuilder<TDbContext> WithJobFailureHandler<THandler>() where THandler : class, IXactJobFailureHandler
        {
            if (!Options.JobFailureHandlers.Contains(typeof(THandler)))
            {
                Options.JobFailureHandlers.Add(typeof(THandler));
            }

            return this;
        }

        /// <summary>
        /// For how many hours, from the time a job was originally scheduled for, a worker that doesn't have the job's type, or its method
        /// with the job's signature, puts it back for another node instead of failing it: during a rolling deployment, a job enqueued by
        /// a node with a newer version. Default 24. 0: it fails at once. Applies to all the queues.
        /// </summary>
        public XactJobsOptionsBuilder<TDbContext> WithUnresolvedJobGracePeriodInHours(int hours)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(hours);

            Options.UnresolvedJobGracePeriodInHours = hours;
            return this;
        }

        /// <summary>
        /// The id of this host: its workers only claim the jobs that may run on it (see <see cref="XactJob.OnHosts(IEnumerable{string})"/>
        /// and <see cref="XactJob.NotOnHosts(IEnumerable{string})"/>). Compared without case; it can't contain ';'. By default, the
        /// machine name. Applies to all the queues.
        /// </summary>
        public XactJobsOptionsBuilder<TDbContext> WithHostId(string hostId)
        {
            Options.HostId = Internal.XactJobHosts.ResolveHostId(hostId);
            return this;
        }

        /// <summary>
        /// Asks <typeparamref name="TGate"/> before every claim whether this node's workers may claim jobs: see
        /// <see cref="IXactJobsWorkerGate"/>. It's registered as a singleton, unless the app registered it. Applies to all the queues.
        /// </summary>
        public XactJobsOptionsBuilder<TDbContext> WithWorkerGate<TGate>() where TGate : class, IXactJobsWorkerGate
        {
            Options.WorkerGate = typeof(TGate);
            return this;
        }

        /// <summary>
        /// Registers <typeparamref name="TNotifier"/> as the <see cref="XactJobsNotifier"/>: e.g. a subclass whose
        /// <c>NotifyOtherProcessesAsync</c> also signals other processes. It's a singleton, resolved both as
        /// <see cref="XactJobsNotifier"/> and as <typeparamref name="TNotifier"/>, the same instance. Don't also register it yourself.
        /// <para>
        /// The registrations are added only if they're missing: if the app registered an <see cref="XactJobsNotifier"/> before the
        /// XactJobs services are added, that one is used, and <typeparamref name="TNotifier"/> is only resolved by its own type.
        /// </para>
        /// </summary>
        public XactJobsOptionsBuilder<TDbContext> WithNotifier<TNotifier>() where TNotifier : XactJobsNotifier
        {
            Options.Notifier = typeof(TNotifier);
            return this;
        }

        /// <summary>
        /// Registers <typeparamref name="TListener"/> as a hosted service: it receives the signals of other processes, and wakes this
        /// process's workers (see <see cref="XactJobsNotificationListener"/>).
        /// </summary>
        public XactJobsOptionsBuilder<TDbContext> WithNotificationListener<TListener>() where TListener : XactJobsNotificationListener
        {
            if (!Options.NotificationListeners.Contains(typeof(TListener)))
            {
                Options.NotificationListeners.Add(typeof(TListener));
            }

            return this;
        }

        public XactJobsOptionsBuilder<TDbContext> WithPriorityQueue(Action<XactJobsQueueOptionsBuilder<TDbContext>>? configureAction = null)
        {
            WithIsolatedQueue(QueueNames.Priority, options =>
            {
                options
                    .WithPollingInterval(4)
                    .WithWorkerCount(2);

                configureAction?.Invoke(options);
            });
            return this;
        }

        public XactJobsOptionsBuilder<TDbContext> WithLongRunningQueue(Action<XactJobsQueueOptionsBuilder<TDbContext>>? configureAction = null)
        {
            WithIsolatedQueue(QueueNames.LongRunning, options =>
            {
                options
                    .WithPollingInterval(10)
                    .WithWorkerCount(2);

                configureAction?.Invoke(options);
            });
            return this;
        }

        public XactJobsOptionsBuilder<TDbContext> WithIsolatedQueue(string queueName, Action<XactJobsQueueOptionsBuilder<TDbContext>>? configureAction = null)
        {
            var builder = new XactJobsQueueOptionsBuilder<TDbContext>();

            configureAction?.Invoke(builder);

            Options.IsolatedQueues[queueName] = builder.Options;

            return this;
        }
    }
}

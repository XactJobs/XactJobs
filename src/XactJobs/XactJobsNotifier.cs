// Copyright (c) 2025 XactJobs
// Licensed under the MIT License. See LICENSE in the repository root.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace XactJobs
{
    /// <summary>
    /// Wakes the workers of a queue, so that jobs enqueued to run now start without waiting for the next poll. Call
    /// <see cref="NotifyAsync(string?, CancellationToken)"/> after the jobs are committed (after <c>SaveChanges</c>, or the commit of
    /// your transaction, a <c>TransactionScope</c> too), and only after enqueuing jobs that should run now.
    /// <para>
    /// A notification is only a hint: the workers' polling is what guarantees that a job runs. A notification that's lost, or that
    /// arrives before the commit is visible, only costs latency: the job runs at the next poll.
    /// </para>
    /// <para>
    /// Registered as a singleton by <c>AddXactJobs</c> (unless the app registered one), also in a process whose queues have no workers,
    /// where waking the local workers does nothing. To also signal other processes, e.g. through a message broker, override
    /// <see cref="NotifyOtherProcessesAsync"/> in a subclass and register it with <c>WithNotifier&lt;T&gt;()</c>; those processes wake
    /// their workers with a <see cref="XactJobsNotificationListener"/>.
    /// </para>
    /// </summary>
    public class XactJobsNotifier
    {
        private readonly QuickPollChannels? _channels;
        private readonly ILogger _logger;

        /// <param name="services">The app's services, from which the notifier takes this process's workers and its logger. A subclass
        /// passes the one it's given.</param>
        public XactJobsNotifier(IServiceProvider services)
        {
            ArgumentNullException.ThrowIfNull(services);

            // null when AddXactJobs wasn't called in this process: there are no workers to wake
            _channels = services.GetService<QuickPollChannels>();
            _logger = services.GetService<ILoggerFactory>()?.CreateLogger<XactJobsNotifier>() ?? NullLogger<XactJobsNotifier>.Instance;
        }

        internal QuickPollChannels? Channels => _channels;

        /// <summary>
        /// Wakes this process's workers of the queue, then calls <see cref="NotifyOtherProcessesAsync"/>. Never throws: an exception of
        /// <see cref="NotifyOtherProcessesAsync"/> is logged. A queue this process doesn't run wakes nothing here.
        /// </summary>
        /// <param name="queue">The queue, null for the default one (<see cref="QueueNames.Default"/>).</param>
        /// <param name="cancellationToken">Passed to <see cref="NotifyOtherProcessesAsync"/>.</param>
        // both overloads are new (RS0026 only guards against making existing calls ambiguous); NotifyAsync() is the default queue
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Both overloads are new: no existing call can become ambiguous.")]
        public ValueTask NotifyAsync(string? queue = null, CancellationToken cancellationToken = default)
        {
            // resolved here, not as the parameter's default value, which would be compiled into the callers
            var resolved = queue ?? QueueNames.Default;

            WakeLocalWorkers(resolved);

            return NotifyOthersSafelyAsync(resolved, cancellationToken);
        }

        /// <summary>
        /// <see cref="NotifyAsync(string?, CancellationToken)"/> once for each distinct queue: e.g. the queues of the jobs a transaction
        /// enqueued.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Both overloads are new: no existing call can become ambiguous.")]
        public async ValueTask NotifyAsync(IEnumerable<string> queues, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(queues);

            foreach (var queue in queues.Select(q => q ?? QueueNames.Default).Distinct(StringComparer.Ordinal).ToList())
            {
                await NotifyAsync(queue, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Signals the other processes that jobs of the queue are due, e.g. by publishing the queue's name to a message broker, which
        /// their <see cref="XactJobsNotificationListener"/> receives. Called by <see cref="NotifyAsync(string?, CancellationToken)"/>,
        /// after it woke this process's workers. Does nothing by default.
        /// <para>
        /// An exception is logged and doesn't reach the caller of <see cref="NotifyAsync(string?, CancellationToken)"/>. Keep it short (a
        /// timeout of its own): the caller waits for it.
        /// </para>
        /// </summary>
        /// <param name="queue">The queue's name, never null: <see cref="QueueNames.Default"/> for the default queue.</param>
        /// <param name="cancellationToken">The caller's token.</param>
        protected virtual ValueTask NotifyOtherProcessesAsync(string queue, CancellationToken cancellationToken)
        {
            return default;
        }

        internal void WakeLocalWorkers(string queue)
        {
            _channels?.TryNotify(queue);
        }

        /// <summary>
        /// Wakes this process's workers of the queue to claim the continuations of finished batches (the dashboard, when it cancels the
        /// last job of a batch). Only local: the other processes check for them once per polling interval.
        /// </summary>
        internal void WakeLocalWorkersForContinuations(string queue)
        {
            _channels?.TryNotifyContinuationsReady(queue);
        }

        private async ValueTask NotifyOthersSafelyAsync(string queue, CancellationToken cancellationToken)
        {
            try
            {
                await NotifyOtherProcessesAsync(queue, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // a cancellation the caller asked for isn't a failure
                if (!cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "Notifying the other processes of the {Queue} queue failed: their workers pick up the jobs at their next poll", queue);
                }
            }
        }
    }
}

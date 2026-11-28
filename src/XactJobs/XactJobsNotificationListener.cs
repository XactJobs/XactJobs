// Copyright (c) 2025 XactJobs
// Licensed under the MIT License. See LICENSE in the repository root.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace XactJobs
{
    /// <summary>
    /// Receives the signals of other processes (sent by their <see cref="XactJobsNotifier"/> subclass) and wakes this process's workers.
    /// Override <see cref="BackgroundService.ExecuteAsync"/> to subscribe to your transport, and call <see cref="WakeLocalWorkers"/> for
    /// each signal. Registered as a hosted service with <c>WithNotificationListener&lt;T&gt;()</c>.
    /// <para>
    /// Never call <see cref="XactJobsNotifier.NotifyAsync(string?, CancellationToken)"/> from a listener: it would send the signal out again,
    /// and every process would echo it to the others.
    /// </para>
    /// <para>
    /// A signal is only a hint: the workers' polling is what guarantees that a job runs. A lost signal, or one that arrives before the
    /// commit is visible, only costs latency. A burst of signals doesn't need grouping: the workers take the pending signals at once, and
    /// poll once for them.
    /// </para>
    /// </summary>
    public abstract class XactJobsNotificationListener : BackgroundService
    {
        private readonly QuickPollChannels? _channels;

        /// <param name="services">The app's services, from which the listener takes this process's workers. A subclass passes the one
        /// it's given.</param>
        protected XactJobsNotificationListener(IServiceProvider services)
        {
            ArgumentNullException.ThrowIfNull(services);

            // null when AddXactJobs wasn't called in this process: there are no workers to wake
            _channels = services.GetService<QuickPollChannels>();
        }

        /// <summary>
        /// Wakes this process's workers of the queue, without signalling other processes. A queue this process doesn't run wakes nothing.
        /// </summary>
        /// <param name="queue">The queue, null for the default one (<see cref="QueueNames.Default"/>).</param>
        protected void WakeLocalWorkers(string? queue = null)
        {
            _channels?.TryNotify(queue ?? QueueNames.Default);
        }
    }
}

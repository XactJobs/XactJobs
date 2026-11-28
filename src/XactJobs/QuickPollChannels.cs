// Copyright (c) 2025 XactJobs
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;

namespace XactJobs
{
    /// <summary>
    /// The wake-up channels of this process's workers, one per queue. Internal: the app wakes workers with <see cref="XactJobsNotifier"/>
    /// (after its commit) or, for signals from other processes, <see cref="XactJobsNotificationListener"/>.
    /// </summary>
    internal class QuickPollChannels
    {
        private readonly Dictionary<string, QuickPollChannel> _channels;

        public QuickPollChannels(Dictionary<string, QuickPollChannel> channels)
        {
            _channels = channels;
        }

        public bool TryGetChannel(string queue, [NotNullWhen(true)] out QuickPollChannel? channel)
        {
            return _channels.TryGetValue(queue, out channel);
        }

        public bool TryNotify(string queue)
        {
            if (!_channels.TryGetValue(queue, out var additionalChannel)) return false;

            additionalChannel.Notify();
            return true;
        }

        /// <summary>
        /// Wakes up the workers of the queue to claim the continuations of finished batches, without waiting for their regular check.
        /// The workers do this on their own when they finish a batch; the dashboard does it when it cancels the last job of one.
        /// </summary>
        public bool TryNotifyContinuationsReady(string queue)
        {
            if (!_channels.TryGetValue(queue, out var channel)) return false;

            channel.NotifyContinuationsReady();
            return true;
        }
    }
}

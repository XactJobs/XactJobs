// Copyright (c) 2025 XactJobs
// Licensed under the MIT License. See LICENSE in the repository root.

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XactJobs.Internal;

namespace XactJobs.DependencyInjection
{
    internal class XactJobsRunnerDispatcher<TDbContext> : BackgroundService where TDbContext: DbContext
    {
        private readonly List<Task> _runnerTasks = [];

        private readonly XactJobsOptions<TDbContext> _options;
        private readonly QuickPollChannels _quickPollChannels;
        private readonly IServiceScopeFactory _scopeFactory;

        private readonly ILoggerFactory _loggerFactory;
        private readonly ILogger<XactJobsRunnerDispatcher<TDbContext>> _logger;

        // shared by the runners of all the queues, so a job method is warned about once
        private readonly XactJobSaveChecker _saveChecker;
        private readonly XactJobsMetrics _metrics;
        private readonly XactJobHooks _hooks;

        // null without WithWorkerGate: the runners don't ask
        private readonly IXactJobsWorkerGate? _gate;

        // normalized: the claims compare it with the jobs' stored hosts
        private readonly string _hostId;

        public XactJobsRunnerDispatcher(XactJobsOptions<TDbContext> options, QuickPollChannels quickPollChannels, IServiceProvider services, IServiceScopeFactory scopeFactory, ILoggerFactory loggerFactory)
        {
            _options = options;
            _quickPollChannels = quickPollChannels;
            _scopeFactory = scopeFactory;
            _loggerFactory = loggerFactory;
            _logger = loggerFactory.CreateLogger<XactJobsRunnerDispatcher<TDbContext>>();
            _saveChecker = new XactJobSaveChecker(options.SaveOutsideTransaction);
            _metrics = new XactJobsMetrics(options.JobTagsInMetrics);
            _hooks = new XactJobHooks([.. options.JobFilters], [.. options.JobFailureHandlers]);
            _gate = options.WorkerGate is { } gateType ? (IXactJobsWorkerGate)services.GetRequiredService(gateType) : null;
            _hostId = XactJobHosts.ResolveHostId(options.HostId);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                // the jobs set to other hosts (OnHosts, NotOnHosts) wait for them: this is the id they're compared with
                _logger.LogInformation("Starting the workers of host {HostId}", _hostId);

                StartRunners(QueueNames.Default, _options, stoppingToken);

                foreach (var (queueName, queueOptions) in _options.IsolatedQueues)
                {
                    StartRunners(queueName, queueOptions, stoppingToken);
                }

                await Task.WhenAll(_runnerTasks)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    _logger.LogError(ex, "Error executing job workers");
                }
            }

            _runnerTasks.Clear();
        }

        /// <summary>
        /// Stopping cancels the stopping token, and what its callbacks throw comes out of the base's StopAsync, once the workers have
        /// stopped: see <see cref="CancellationExtensions"/>.
        /// </summary>
        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            try
            {
                await base.StopAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (AggregateException ex)
            {
                _logger.LogThrowingCallback(ex);
            }
        }

        private void StartRunners(string queueName, XactJobsOptionsBase<TDbContext> options, CancellationToken stoppingToken)
        {
            foreach (var initialDelayMs in GetInitialDelaysMs(options.PollingIntervalInSeconds, options.WorkerCount, Random.Shared))
            {
                StartRunner(queueName, initialDelayMs, options, stoppingToken);
            }
        }

        private void StartRunner(string queueName, int initialDelayMs, XactJobsOptionsBase<TDbContext> options, CancellationToken stoppingToken)
        {
            try
            {
                if (!_quickPollChannels.TryGetChannel(queueName, out var quickPollChannel))
                {
                    _logger.LogWarning("Could not find a QuickPoll channel for queue {Queue}", queueName);
                    return;
                }

                _logger.LogInformation("Starting the runner for the {Queue} queue", queueName);

                var runnerLogger = _loggerFactory.CreateLogger<XactJobRunner<TDbContext>>();

                var runner = new XactJobRunner<TDbContext>(queueName, quickPollChannel, _quickPollChannels, options, _saveChecker, _hooks, _gate, TimeSpan.FromHours(_options.UnresolvedJobGracePeriodInHours), _hostId, _metrics, _scopeFactory, runnerLogger);

                _runnerTasks.Add(runner.ExecuteAsync(stoppingToken, initialDelayMs));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to start the runner for the {Queue} queue", queueName ?? "default");
            }
        }

        /// <summary>
        /// The initial delays of a queue's workers: one step (the polling interval divided by the workers) apart, so they take turns, after
        /// one random offset in [0, step) for the whole queue, so that processes started at the same moment (e.g. the replicas of a
        /// deployment) don't poll in lockstep.
        /// </summary>
        internal static int[] GetInitialDelaysMs(int pollingIntervalInSeconds, int workerCount, Random random)
        {
            if (workerCount <= 0) return [];

            var stepMs = pollingIntervalInSeconds * 1000 / workerCount;
            var offsetMs = stepMs > 0 ? random.Next(stepMs) : 0;

            return [.. Enumerable.Range(0, workerCount).Select(i => offsetMs + stepMs * i)];
        }
    }
}

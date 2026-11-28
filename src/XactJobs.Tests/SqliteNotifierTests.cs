using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XactJobs.DependencyInjection;

namespace XactJobs.Tests;

/// <summary>
/// <see cref="XactJobsNotifier"/> and <see cref="XactJobsNotificationListener"/>: the wake-ups of the workers after a commit, and from other
/// processes. The polling interval is 300 seconds, so a job that runs during a test was woken, not polled.
/// </summary>
public class SqliteNotifierTests : IAsyncLifetime
{
    private const string Reports = "reports";
    private const int NoPollingDuringTheTest = 300;

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(30);

    private readonly Recorder _recorder = new();
    private readonly LogCollector _logs = new();

    // this connection keeps the memory DB alive during the test
    private readonly SqliteConnection _memoryConnection;
    private readonly string _connectionString = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;";

    private IHost? _host;

    public SqliteNotifierTests()
    {
        _memoryConnection = new SqliteConnection(_connectionString);
    }

    public Task InitializeAsync() => _memoryConnection.OpenAsync();

    public async Task DisposeAsync()
    {
        if (_host != null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }

        await _memoryConnection.DisposeAsync();
    }

    [Fact]
    public async Task NotifyAsync_WakesTheQueuesWorkers_BeforeThePollingInterval()
    {
        await StartHostAsync();

        var job = await EnqueueDueAsync(QueueNames.Default);

        await Notifier.NotifyAsync();

        Assert.Equal(XactJobStatus.Completed, (await WaitForHistoryAsync(job.Id)).Status);
    }

    [Fact]
    public async Task NotifyAsync_WakesTheWorkersOfAnIsolatedQueue()
    {
        await StartHostAsync();

        var job = await EnqueueDueAsync(Reports);

        await Notifier.NotifyAsync(Reports);

        Assert.Equal(XactJobStatus.Completed, (await WaitForHistoryAsync(job.Id)).Status);
    }

    [Fact]
    public async Task NotifyAsync_OfAQueueThisProcessDoesntRun_IsANoOp_ButTheHookGetsIt()
    {
        await StartHostAsync(o => o.WithNotifier<RecordingNotifier>());

        var job = await EnqueueDueAsync(QueueNames.Default);

        await Notifier.NotifyAsync("not-run-here");

        Assert.Equal(["not-run-here"], _recorder.Queues);

        // nothing woke the default queue's worker
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.False(await WithDbAsync(db => db.JobHistory.AnyAsync(h => h.Id == job.Id)));
    }

    [Fact]
    public async Task Null_IsTheDefaultQueue_AndTheHookGetsItsName()
    {
        await StartHostAsync(o => o.WithNotifier<RecordingNotifier>());

        var job = await EnqueueDueAsync(QueueNames.Default);

        await Notifier.NotifyAsync(queue: null, CancellationToken.None);

        Assert.Equal([QueueNames.Default], _recorder.Queues);
        Assert.Equal(XactJobStatus.Completed, (await WaitForHistoryAsync(job.Id)).Status);
    }

    [Fact]
    public async Task NotifyAsync_OfSeveralQueues_NotifiesEachDistinctQueueOnce()
    {
        await StartHostAsync(o => o.WithNotifier<RecordingNotifier>());

        var defaultJob = await EnqueueDueAsync(QueueNames.Default);
        var reportsJob = await EnqueueDueAsync(Reports);

        await Notifier.NotifyAsync([Reports, QueueNames.Default, Reports, null!]);

        Assert.Equal([Reports, QueueNames.Default], _recorder.Queues);
        Assert.Equal(XactJobStatus.Completed, (await WaitForHistoryAsync(defaultJob.Id)).Status);
        Assert.Equal(XactJobStatus.Completed, (await WaitForHistoryAsync(reportsJob.Id)).Status);
    }

    [Fact]
    public async Task Notifier_ResolvesInAProcessWithoutWorkers()
    {
        var services = new ServiceCollection();

        services.AddLogging();
        services.AddDbContext<TestDbContext>(options => options.UseSqlite(_connectionString));
        services.AddXactJobs<TestDbContext>(options => options.WithWorkerCount(0));

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        var notifier = provider.GetRequiredService<XactJobsNotifier>();

        Assert.Equal(typeof(XactJobsNotifier), notifier.GetType());

        await notifier.NotifyAsync();
        await notifier.NotifyAsync(Reports);
    }

    [Fact]
    public async Task Notifier_WorksWithoutAddXactJobs_AndOnlyCallsTheHook()
    {
        var services = new ServiceCollection();

        services.AddSingleton(_recorder);
        services.AddSingleton<XactJobsNotifier, RecordingNotifier>();

        await using var provider = services.BuildServiceProvider();

        await provider.GetRequiredService<XactJobsNotifier>().NotifyAsync();

        Assert.Equal([QueueNames.Default], _recorder.Queues);
    }

    [Fact]
    public async Task SubclassRegisteredWithWithNotifier_IsTheOneUsed_AsOneInstance()
    {
        await StartHostAsync(o => o.WithNotifier<RecordingNotifier>());

        var notifier = Notifier;

        Assert.IsType<RecordingNotifier>(notifier);
        Assert.Same(notifier, _host!.Services.GetRequiredService<RecordingNotifier>());

        await notifier.NotifyAsync(Reports);

        Assert.Equal([Reports], _recorder.Queues);
    }

    [Fact]
    public void NotifierTheAppRegistered_IsKept()
    {
        var services = new ServiceCollection();

        services.AddSingleton<XactJobsNotifier, RecordingNotifier>();
        services.AddXactJobs<TestDbContext>(options => options.WithNotifier<ThrowingNotifier>());

        var notifier = Assert.Single(services, d => d.ServiceType == typeof(XactJobsNotifier));
        Assert.Equal(typeof(RecordingNotifier), notifier.ImplementationType);
    }

    [Fact]
    public void NotifierOrListenerTypeThatIsntOne_IsRefusedByAddXactJobs()
    {
        var services = new ServiceCollection();

        var ex = Assert.Throws<InvalidOperationException>(() => services.AddXactJobs<TestDbContext>(options =>
        {
            options.Options.Notifier = typeof(Recorder);
            options.Options.NotificationListeners.Add(typeof(XactJobsNotificationListener));
        }));

        Assert.Contains($"{typeof(Recorder).FullName} doesn't derive from {nameof(XactJobsNotifier)}", ex.Message);
        Assert.Contains($"{typeof(XactJobsNotificationListener).FullName} isn't a concrete class", ex.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HookException_IsLogged_DoesntReachTheCaller_AndLocalWorkersStillWake(bool throwsSynchronously)
    {
        await StartHostAsync(o => o.WithNotifier<ThrowingNotifier>());

        ((ThrowingNotifier)Notifier).ThrowsSynchronously = throwsSynchronously;

        var job = await EnqueueDueAsync(QueueNames.Default);

        await Notifier.NotifyAsync();

        Assert.Equal(XactJobStatus.Completed, (await WaitForHistoryAsync(job.Id)).Status);

        var warning = Assert.Single(_logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Notifying the other processes"));
        Assert.Contains(QueueNames.Default, warning.Message);
        Assert.IsType<InvalidOperationException>(warning.Exception);
    }

    [Fact]
    public async Task HookCancelledByTheCaller_DoesntThrow_NorLogAWarning()
    {
        await StartHostAsync(o => o.WithNotifier<CancelledNotifier>());

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Notifier.NotifyAsync(Reports, cts.Token);

        Assert.DoesNotContain(_logs.Entries, e => e.Level >= LogLevel.Warning && e.Message.Contains("Notifying the other processes"));
    }

    [Fact]
    public async Task ListenersWakeLocalWorkers_WakesTheQueuesWorkers()
    {
        await StartHostAsync(o => o.WithNotificationListener<TestListener>());

        var listener = _host!.Services.GetServices<IHostedService>().OfType<TestListener>().Single();

        var reportsJob = await EnqueueDueAsync(Reports);
        await listener.Signals.Writer.WriteAsync(Reports);
        Assert.Equal(XactJobStatus.Completed, (await WaitForHistoryAsync(reportsJob.Id)).Status);

        // null is the default queue
        var defaultJob = await EnqueueDueAsync(QueueNames.Default);
        await listener.Signals.Writer.WriteAsync(null);
        Assert.Equal(XactJobStatus.Completed, (await WaitForHistoryAsync(defaultJob.Id)).Status);
    }

    [Fact]
    public void WorkersOfAQueue_StayOneStepApart_AfterTheRandomOffset()
    {
        var offsets = new HashSet<int>();

        for (var seed = 0; seed < 50; seed++)
        {
            var delays = XactJobsRunnerDispatcher<TestDbContext>.GetInitialDelaysMs(6, 3, new Random(seed));

            Assert.Equal(3, delays.Length);
            Assert.InRange(delays[0], 0, 1999);
            Assert.Equal([2000, 2000], delays.Zip(delays.Skip(1), (a, b) => b - a));

            offsets.Add(delays[0]);
        }

        // random per process: not all the same
        Assert.True(offsets.Count > 1);

        Assert.Empty(XactJobsRunnerDispatcher<TestDbContext>.GetInitialDelaysMs(6, 0, new Random(0)));
        Assert.InRange(Assert.Single(XactJobsRunnerDispatcher<TestDbContext>.GetInitialDelaysMs(1, 1, new Random(0))), 0, 999);
    }

    private XactJobsNotifier Notifier => _host!.Services.GetRequiredService<XactJobsNotifier>();

    private async Task StartHostAsync(Action<XactJobsOptionsBuilder<TestDbContext>>? configure = null)
    {
        var builder = Host.CreateApplicationBuilder();

        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(_logs);

        builder.Services.AddDbContext<TestDbContext>(options => options.UseSqlite(_connectionString));
        builder.Services.AddSingleton(_recorder);

        builder.Services.AddXactJobs<TestDbContext>(options =>
        {
            options
                .WithWorkerCount(1)
                .WithPollingInterval(NoPollingDuringTheTest)
                .WithIsolatedQueue(Reports, q => q.WithWorkerCount(2).WithPollingInterval(NoPollingDuringTheTest));

            configure?.Invoke(options);
        });

        _host = builder.Build();

        await WithDbAsync(db => db.Database.EnsureCreatedAsync());

        await _host.StartAsync();
    }

    private Task<XactJob> EnqueueDueAsync(string queue)
    {
        return WithDbAsync(async db =>
        {
            // already due, so that it doesn't depend on the clocks of the app and the database
            var job = db.JobScheduleAt<NotifiedJobs>(x => x.Run(), DateTime.UtcNow.AddMinutes(-1), queue);
            await db.SaveChangesAsync();
            return job;
        });
    }

    private async Task<T> WithDbAsync<T>(Func<TestDbContext, Task<T>> action)
    {
        using var scope = _host!.Services.CreateScope();

        return await action(scope.ServiceProvider.GetRequiredService<TestDbContext>());
    }

    private async Task<XactJobHistory> WaitForHistoryAsync(long jobId)
    {
        var deadline = DateTime.UtcNow + WaitTimeout;

        while (true)
        {
            var history = await WithDbAsync(db => db.JobHistory.AsNoTracking().FirstOrDefaultAsync(h => h.Id == jobId));

            if (history != null) return history;

            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for the history of job {jobId}");

            await Task.Delay(50);
        }
    }

    public sealed class Recorder
    {
        private readonly ConcurrentQueue<string> _queues = new();

        public List<string> Queues => [.. _queues];

        public void Add(string queue) => _queues.Enqueue(queue);
    }

    public sealed class RecordingNotifier(IServiceProvider services, Recorder recorder) : XactJobsNotifier(services)
    {
        protected override ValueTask NotifyOtherProcessesAsync(string queue, CancellationToken cancellationToken)
        {
            recorder.Add(queue);
            return ValueTask.CompletedTask;
        }
    }

    public sealed class ThrowingNotifier(IServiceProvider services) : XactJobsNotifier(services)
    {
        public bool ThrowsSynchronously { get; set; }

        protected override ValueTask NotifyOtherProcessesAsync(string queue, CancellationToken cancellationToken)
        {
            if (ThrowsSynchronously) throw new InvalidOperationException("The broker is down");

            return PublishAsync();
        }

        private static async ValueTask PublishAsync()
        {
            await Task.Yield();
            throw new InvalidOperationException("The broker is down");
        }
    }

    public sealed class CancelledNotifier(IServiceProvider services) : XactJobsNotifier(services)
    {
        protected override async ValueTask NotifyOtherProcessesAsync(string queue, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }

    /// <summary>
    /// A listener whose transport is a channel the test writes to.
    /// </summary>
    public sealed class TestListener(IServiceProvider services) : XactJobsNotificationListener(services)
    {
        public Channel<string?> Signals { get; } = Channel.CreateUnbounded<string?>();

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await foreach (var queue in Signals.Reader.ReadAllAsync(stoppingToken))
            {
                WakeLocalWorkers(queue);
            }
        }
    }

    public class NotifiedJobs
    {
        public void Run()
        {
        }
    }

    private sealed class LogCollector : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> _entries = new();

        public List<(LogLevel Level, string Message, Exception? Exception)> Entries => [.. _entries];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            _entries.Enqueue((logLevel, formatter(state, exception), exception));
        }

        public void Dispose()
        {
        }
    }
}

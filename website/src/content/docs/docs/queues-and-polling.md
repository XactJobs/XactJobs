---
title: Queues and polling
description: Isolated queues with their own workers, how workers poll and pick up batches of jobs, BatchSize, waking the workers after a commit, and low latency across processes.
---

## Isolated queues

XactJobs can run isolated workers for named queues. A job goes to a queue when it's enqueued:

```csharp
dbContext.JobEnqueue(() => Console.WriteLine("Job 1"), QueueNames.Priority);
dbContext.JobEnqueue(() => Console.WriteLine("Job 2"), QueueNames.LongRunning);

dbContext.SaveChanges();
```

Each queue has its own workers, configured at startup:

```csharp
builder.Services.AddXactJobs<UserDbContext>(options =>
{
    options.WithPriorityQueue();     // 2 workers, polling every 4 seconds
    options.WithLongRunningQueue(queue => queue.WithMaxDegreeOfParallelism(2)); // 2 workers, polling every 10 seconds
    options.WithIsolatedQueue("reports", queue => queue.WithWorkerCount(1));
});
```

| Queue | Name | Configured with |
|---|---|---|
| Default | `QueueNames.Default` (`*`) | the options themselves: 2 workers, polling every 6 seconds |
| Priority | `QueueNames.Priority` (`p`) | `WithPriorityQueue()`: 2 workers, polling every 4 seconds |
| Long-running | `QueueNames.LongRunning` (`l`) | `WithLongRunningQueue()`: 2 workers, polling every 10 seconds |
| Your own | any name | `WithIsolatedQueue(name)` |

An isolated queue has its own settings (workers, parallelism, batch size, polling, lease, shutdown timeout, retry strategy and periodic
jobs), set in its configure action. It doesn't take them from the default queue. Long-running jobs are best kept in their own queue (see below).

`dbContext.JobGetQueuesAsync()` returns the queues that have jobs, e.g. for a monitor. The database jumps from one queue to the next in
the job table's primary key, which starts with the queue, so it doesn't read the whole table during a backlog (a `DISTINCT` would, on
most databases).

## Polling

A worker polls the database for due jobs and picks up a batch of them: it reserves them for a while (a lease, `WithLeaseDuration`), so no
other worker runs them, and extends the lease while a job runs. It runs up to `MaxDegreeOfParallelism` jobs at a time, and holds a batch of
jobs it picked up: by default twice as many, so that each slot has a job waiting for it. A free slot takes one of the jobs the worker holds,
without waiting for the next poll. A slow job only occupies its own slot.

If a poll fills the batch there is likely a backlog, so the worker polls again once fewer jobs wait than it can run, instead of once for
each job that finishes: when the jobs it holds are done, or after a second if some are still running. Otherwise it waits for the polling
interval or a [notification](#waking-the-workers). Polling can stop only if all the slots are occupied, so long-running jobs are best kept
in their own queue.

The workers of a queue start at staggered times: with 2 workers polling every 6 seconds, the second one starts 3 seconds after the first.
The first one starts after a random part of those 3 seconds, chosen once per queue and process, so that replicas started at the same moment
(e.g. by a deployment) don't poll in lockstep.

**A due job waits at most the polling interval divided by the queue's workers** (3 seconds by default). More replicas usually shorten the
wait, but don't guarantee it: each replica's workers are evenly spaced, but the replicas' polls can fall close together. The bound holds
while the workers have free slots and their polls succeed: a worker whose slots are all occupied doesn't poll, one whose poll failed waits
longer before the next (up to 5 intervals), and a closed [worker gate](#worker-gate) claims nothing. A notification less than a second
before a worker's regular poll takes the place of that poll, which can add up to a second.

While a job runs, its lease is extended automatically, every three quarters of `WithLeaseDuration` (default 120 seconds).

## Batch size

`WithBatchSize` changes the batch. A larger one means fewer polls, which helps short jobs: on PostgreSQL, 2 workers running 4 no-op jobs at
a time each drained a backlog about twice as fast with a batch of 100 as with no batch (see [Throughput](../throughput/)).

The cost is that the jobs a worker holds wait for its slots, also when another worker is idle, and wait for their leases to expire if the
worker crashes. At or below `MaxDegreeOfParallelism`, there's no batch: a worker only picks up jobs it can start immediately, so they never
wait behind a slow job while another worker is free. When the worker stops, the jobs it holds that haven't started are released right away,
for the other workers.

```csharp
builder.Services.AddXactJobs<UserDbContext>(options =>
{
    options
        .WithWorkerCount(2)
        .WithMaxDegreeOfParallelism(4)
        .WithBatchSize(100);
});
```

## Worker gate

A worker gate lets the application decide at run time whether this node's workers may claim jobs: e.g. the same service runs on several
machines, and one marked inactive in the application's database must not take jobs from the others. It starts claiming again once it's
marked active.

```csharp
public class ActiveNodeGate(IServiceScopeFactory scopeFactory) : IXactJobsWorkerGate
{
    private bool _active;
    private DateTime _readAt;

    public async ValueTask<bool> CanClaimAsync(string queueName, CancellationToken cancellationToken)
    {
        // asked by every worker at every poll: read the node's state every few seconds
        if (DateTime.UtcNow - _readAt > TimeSpan.FromSeconds(5))
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();

            _active = await db.Nodes.AnyAsync(n => n.Name == Environment.MachineName && n.IsActive, cancellationToken);
            _readAt = DateTime.UtcNow;
        }

        return _active;
    }
}

builder.Services.AddXactJobs<UserDbContext>(options => options.WithWorkerGate<ActiveNodeGate>());
```

- It's asked before every claim, by every worker of every queue (`queueName` is `QueueNames.Default` or an isolated queue's name), also
  when a [notification](#waking-the-workers) or a finished batch wakes a worker. False claims nothing, and the worker asks again at its next poll.
- Only claiming stops: the jobs a worker already holds or runs finish, and their leases are extended as usual.
- An exception counts as false, and is logged as an error. The worker keeps polling.
- A worker logs when its gate closes, and when it opens again.
- It's a singleton, registered by `WithWorkerGate` unless the app registered it. Without a gate, the workers always claim, as before.

## Hosts

Some jobs can only run on some machines: one reaches a file share, a printer or a partner's network that the others can't. `OnHosts`
limits a job to the hosts whose workers may claim it, and `NotOnHosts` keeps it off some hosts. Where the names come from is up to the
app, e.g. its configuration:

```csharp
dbContext.JobEnqueue<ScanImporter>(x => x.Import(batchId))
    .OnHosts(configuration.GetSection("Jobs:ScanHosts").Get<string[]>() ?? []);

dbContext.JobEnqueue<ReportBuilder>(x => x.Build(reportId))
    .NotOnHosts("app-03");

await dbContext.SaveChangesAsync();
```

Each process is a host, with an id: its machine name, or the one it's given, e.g. from its own configuration:

```csharp
builder.Services.AddXactJobs<UserDbContext>(options => options.WithHostId(builder.Configuration["Jobs:HostId"] ?? Environment.MachineName));
```

- A host's workers claim a job only if the host is one of the job's allowed hosts (or the job has none), and not one of its forbidden
  hosts. The claims of every database filter on it, so a host never leases a job it may not run. A job that no running host may claim
  waits: it isn't failed. Each host logs its id when its workers start, and the dashboard shows each job's hosts.
- Host ids are compared without case, as whole names (`app-1` isn't `app-10`). An id can't be empty or contain `;`, and a list has at
  most 2000 characters: it's stored as `;app-01;app-02;`. `OnHosts` and `NotOnHosts` replace the list set before.
- They're set on a job before `SaveChanges`: one from `JobEnqueue`, `JobScheduleAt`, `JobScheduleIn` or `ContinueWith`, or one of a
  batch's `Jobs`. A continuation has its own hosts. Retries keep them, and so do the history and the dashboard's *Retry*.
- A periodic job gets them on its attribute (`OnHosts = ["app-01"]`) or its schedule
  (`new XactCronSchedule(Cron.Daily()).OnHosts("app-01")`), and each run gets them (see [Periodic jobs](../periodic-jobs/#hosts)).
- Where machine names change (containers, pods), give each host its id with `WithHostId`. Hosts with the same id are interchangeable:
  they run the same jobs.
- The jobs keep the names they were enqueued with. When a machine is replaced by one with another name, the jobs allowed only on the old
  one wait, and a list that forbids it no longer matters.
- The lists aren't indexed: a claim reads past the due jobs of its queue that its host may not run. A few of them don't matter, but
  thousands of due jobs that no running host may claim make every claim of that queue read them. For many jobs of a kind that only some
  hosts run, an [isolated queue](#isolated-queues) that only those hosts configure is the better tool.
- The [worker gate](#worker-gate) stops all of a host's claims, at run time; a job's hosts decide which hosts may claim that job.

## Waking the workers

A job enqueued to run now waits for the next poll. To start it right away, call `XactJobsNotifier.NotifyAsync` after the commit: it wakes
the queue's workers in this process. `XactJobsNotifier` is registered as a singleton by `AddXactJobs`.

```csharp
public class OrdersController(UserDbContext db, XactJobsNotifier notifier) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Place(Order order, CancellationToken cancellationToken)
    {
        db.Orders.Add(order);
        db.JobEnqueue<OrderJobs>(x => x.SendConfirmationAsync(order.Id, CancellationToken.None));

        await db.SaveChangesAsync(cancellationToken);

        // after the commit: the workers can see the job now
        await notifier.NotifyAsync(cancellationToken: cancellationToken);

        return Ok();
    }
}
```

- **Call it after the commit**, however you commit: after `SaveChanges`, after your transaction's `Commit`, or after a `TransactionScope`
  is completed and disposed. Before the commit, the workers can't see the jobs yet.
- **Call it only after enqueuing jobs that should run now.** A scheduled job, or a transaction that rolled back, gains nothing from it, and
  each call is a poll.
- `NotifyAsync()` wakes the default queue, `NotifyAsync(QueueNames.Priority)` an isolated one, and `NotifyAsync(queues)` each distinct
  queue of a list once. A queue this process doesn't run wakes nothing here.
- It never throws: see [Low latency across processes](#low-latency-across-processes) for a subclass that signals other processes, whose
  failures are logged.
- It also resolves in a process whose queues have no workers (`WithWorkerCount(0)`), where it wakes nothing.
- A burst needs no grouping: a worker that wakes takes all the pending notifications (up to its batch) and polls once for them.

A notification is only a hint: polling is what guarantees that a job runs. A notification that's lost, or that arrives before the commit
is visible, only costs latency: the job runs at the next poll.

A job enqueued to run now is scheduled for the current time of the application. If that's still in the future for the database when the
worker polls (the clocks differ, or on SQLite within the same millisecond), the job runs at the next regular poll.

## Low latency across processes

**Workers in the same process as the enqueue:** calling `NotifyAsync` after the commit is enough, also with many replicas. Each replica
wakes its own workers for the jobs it enqueued.

**Workers in a separate process** (e.g. a web app enqueues, a worker service runs the jobs) don't see this process's notifications. Either:

- give the jobs that need it an isolated queue polled every second: `WithIsolatedQueue("fast", q => q.WithPollingInterval(1))` in the
  worker service. An idle poll is one indexed query; or
- signal the other processes: a subclass of `XactJobsNotifier` sends the signal, and a `XactJobsNotificationListener` in each worker
  process receives it and wakes its workers.

For example with Redis pub/sub (StackExchange.Redis; XactJobs has no dependency on it). The process that enqueues:

```csharp
public class RedisNotifier(IServiceProvider services, IConnectionMultiplexer redis) : XactJobsNotifier(services)
{
    public static readonly RedisChannel Channel = RedisChannel.Literal("xactjobs:due");

    // called by NotifyAsync, after the base class woke this process's workers. The base class also catches and logs an exception
    // from here, so the caller of NotifyAsync never sees it
    protected override async ValueTask NotifyOtherProcessesAsync(string queue, CancellationToken cancellationToken)
    {
        // a short timeout: the caller waits for this, and a lost signal only costs latency
        await redis.GetSubscriber().PublishAsync(Channel, queue).WaitAsync(TimeSpan.FromMilliseconds(500), cancellationToken);
    }
}

builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect("localhost"));
builder.Services.AddXactJobs<UserDbContext>(options => options.WithNotifier<RedisNotifier>());
```

The processes that run the workers:

```csharp
public class RedisNotificationListener(IServiceProvider services, IConnectionMultiplexer redis) : XactJobsNotificationListener(services)
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var subscriber = redis.GetSubscriber();

        // each message is a queue's name. Never call XactJobsNotifier.NotifyAsync here: it would send the signal out again
        await subscriber.SubscribeAsync(RedisNotifier.Channel, (_, queue) => WakeLocalWorkers(queue.ToString()));

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        finally
        {
            await subscriber.UnsubscribeAsync(RedisNotifier.Channel);
        }
    }
}

builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect("localhost"));
builder.Services.AddXactJobs<UserDbContext>(options => options.WithNotificationListener<RedisNotificationListener>());
```

- `WithNotifier<T>()` registers the subclass as a singleton, resolved both as `XactJobsNotifier` and as its own type, one instance.
  Don't also register it yourself. An `XactJobsNotifier` the app registered before `AddXactJobs` is kept, and used instead.
- `WakeLocalWorkers(queue)` is the only XactJobs method a listener needs. A listener must never call `XactJobsNotifier.NotifyAsync`, which
  would send the signal out again, and every process would echo it to the others.
- A process that does both registers both. It also receives its own messages, and wakes its workers a second time, which costs nothing:
  the workers take the pending notifications at once.
- Bursts need no extra grouping on the listener's side, for the same reason. On the sending side, notify once per transaction, not once
  per job: `NotifyAsync(queues)` takes the queues of all its jobs.
- If Redis is down, `NotifyAsync` logs a warning and returns: the jobs run at the workers' next poll.

### Many replicas and queues

Every idle worker polls once per interval: 20 replicas with 4 queues of 2 workers each, polling every 6 seconds, make about 27 queries a
second against an idle database. An app with many of them can poll less often (e.g. `WithPollingInterval(30)`) and notify the jobs that
should run now, as above. Then these wait for the next poll, up to the longer polling interval divided by a process's workers:

- scheduled jobs, and retries, whose time comes without a notification,
- periodic runs,
- jobs whose leases a stopping replica cleared, and jobs of a crashed worker once their leases expire,
- a notified job whose own process had no free slot: without a listener, the other replicas weren't told,
- continuations of a batch that finished on another process, which each worker checks for once per polling interval.

### Why not PostgreSQL's LISTEN/NOTIFY

XactJobs doesn't use it, on purpose. A transaction that calls `NOTIFY` takes a global lock when it commits, so the commits of all the
transactions that enqueue jobs would serialize on it, across the whole database. And `LISTEN` needs a session that stays open, which
doesn't work through PgBouncer in transaction mode. Polling, with a notifier where latency matters, has neither cost.

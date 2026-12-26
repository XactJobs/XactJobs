---
title: A database per tenant
description: Run the jobs of an app whose tenants each have a database of their own, with a host per tenant in the same process, and a dashboard for each.
---

In an app with a database per tenant, a tenant's jobs belong in its own database: a job commits in the same transaction as the tenant's
data. Enqueuing needs nothing special, since a job goes to the database of the `DbContext` it's enqueued on.

The workers need one thing more: `AddXactJobs` runs the jobs of one database. So the app runs **a small host for each tenant**, inside its own
process. Each host has the tenant's database, its own workers and its own periodic jobs, and if one tenant's database is down, the
others' jobs go on.

This page is for a list of tenants that's known when the app starts. The XactJobs tables must be in every tenant's database, created and
[upgraded](../upgrading/) with the same scripts or migrations.

## The tenant

A scoped service holds the current tenant, and the `DbContext` takes its connection string from it. The requests and the jobs share these
registrations:

```csharp
public record Tenant(string Id, string Name, string ConnectionString);

// scoped: the tenant of a request, or of a tenant's host
public class CurrentTenant
{
    private Tenant? _value;

    public Tenant Value
    {
        get => _value ?? throw new InvalidOperationException("There's no current tenant.");

        // only once: a DbContext that was already created would stay on the first tenant's database
        set => _value = _value == null || _value == value
            ? value
            : throw new InvalidOperationException($"The current tenant is already {_value.Id}.");
    }
}

public static class AppServices
{
    // what both the requests and the jobs use
    public static IServiceCollection AddAppServices(this IServiceCollection services) => services
        .AddDbContext<UserDbContext>((sp, options) =>
            options.UseNpgsql(sp.GetRequiredService<CurrentTenant>().Value.ConnectionString))
        .AddScoped<InvoiceJobs>();
}
```

A request sets `CurrentTenant` in the way the app already finds its tenant, e.g. in a middleware that reads the subdomain. It has to run
before anything uses the `DbContext`.

### With EF migrations

There's no current tenant when `dotnet ef` runs, so it needs a factory for the `DbContext`:

```csharp
public class UserDbContextFactory : IDesignTimeDbContextFactory<UserDbContext>
{
    public UserDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<UserDbContext>().UseNpgsql().Options);
}
```

`dotnet ef migrations add` then works as usual. Apply the migrations to each tenant's database:

```bash
dotnet ef database update --connection "Host=...;Database=acme"
```

## The hosts

A hosted service of the web app creates the tenants' hosts, and starts and stops them with it:

```csharp
public sealed class TenantJobHosts(
    IConfiguration configuration, IHostEnvironment environment, IOptions<HostOptions> hostOptions, ILoggerFactory loggerFactory,
    PriceCache prices) : IHostedService
{
    private readonly Dictionary<string, IHost> _hosts = [];

    public IReadOnlyList<Tenant> Tenants { get; } = configuration.GetSection("Tenants").Get<Tenant[]>() ?? [];

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var tenant in Tenants)
        {
            _hosts[tenant.Id] = CreateHost(tenant);
        }

        await Task.WhenAll(_hosts.Values.Select(host => host.StartAsync(cancellationToken)));
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await Task.WhenAll(_hosts.Values.Select(host => host.StopAsync(cancellationToken)));

        foreach (var host in _hosts.Values) host.Dispose();
    }

    public ValueTask NotifyAsync(string tenantId, string? queue, CancellationToken cancellationToken) =>
        _hosts[tenantId].Services.GetRequiredService<XactJobsNotifier>().NotifyAsync(queue, cancellationToken);

    private IHost CreateHost(Tenant tenant)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new() { EnvironmentName = environment.EnvironmentName });

        builder.Configuration.AddConfiguration(configuration);

        // the web app's own instances: its shutdown timeout, its logging, and the singletons the jobs share with it
        builder.Services.AddSingleton(hostOptions);
        builder.Services.AddSingleton(loggerFactory);
        builder.Services.AddSingleton(prices);

        // the web app stops the hosts, not Ctrl+C or SIGTERM
        builder.Services.AddSingleton<IHostLifetime, NoLifetime>();

        builder.Services.AddScoped(_ => new CurrentTenant { Value = tenant });
        builder.Services.AddAppServices();

        builder.Services.AddXactJobs<UserDbContext>(options => options
            .WithWorkerCount(1)
            .WithMaxDegreeOfParallelism(4));

        return builder.Build();
    }

    private sealed class NoLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
```

In `Program.cs`, without `AddXactJobs`, since the web app itself has no workers:

```csharp
builder.Services.AddScoped<CurrentTenant>();
builder.Services.AddAppServices();

builder.Services.AddSingleton<TenantJobHosts>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<TenantJobHosts>());
```

- **Singletons.** Each host has its own services, so a singleton registered in `AddAppServices` exists once per host. To share the web app's
  instance, pass it in, like `PriceCache` above. The web app disposes it, the hosts don't.
- **Workers and connections are per tenant.** The [defaults](../configuration/#each-queue) are for one database: with many tenants, start with
  one worker and a low parallelism. Each database has its own connection pool, and polling keeps about one connection open for each tenant
  and process. If the databases are on one server, count them all.
- **Several replicas** can each run all the hosts: a job is leased to one worker, as always.
- **PostgreSQL with more than 20 tenants, on EF Core 8 or 9:** give `UseNpgsql` a connection string, as above, not an `NpgsqlDataSource` per
  tenant. EF would build its internal services for each data source, and throws `ManyServiceProvidersCreatedWarning` above 20.

## Waking the workers

The hosts are in the same process, so a request can [wake its tenant's workers](../queues-and-polling/#waking-the-workers) after the commit.
A notifier for the web app passes the notification on to the current tenant's host:

```csharp
public class TenantNotifier(IServiceProvider services, TenantJobHosts hosts, CurrentTenant tenant) : XactJobsNotifier(services)
{
    protected override ValueTask NotifyOtherProcessesAsync(string queue, CancellationToken cancellationToken) =>
        hosts.NotifyAsync(tenant.Value.Id, queue, cancellationToken);
}

// scoped, as the current tenant is
builder.Services.AddScoped<XactJobsNotifier, TenantNotifier>();
```

The app then calls `XactJobsNotifier.NotifyAsync` as usual, and so does the dashboard for its *Run now*, *Retry* and *Trigger*.

## The dashboard

The [dashboard](../dashboard/) shows the database of the request's `DbContext`: one tenant at a time. If the app finds the tenant by its
subdomain, there's nothing more to do. Otherwise, give each tenant's dashboard a path of its own, e.g. `/tenants/acme/XactJobs`. The
dashboard's links keep it, so each browser tab can show a different tenant:

```csharp
builder.Services.AddXactJobsUI<UserDbContext>(options => options.RequireAuthorizationPolicy("JobAdmins"));

var app = builder.Build();

app.UseAuthentication();

// /tenants/acme/XactJobs: the dashboard at /XactJobs, for the tenant acme
app.Use((context, next) =>
{
    var hosts = context.RequestServices.GetRequiredService<TenantJobHosts>();

    foreach (var tenant in hosts.Tenants)
    {
        if (context.Request.Path.StartsWithSegments($"/tenants/{tenant.Id}", out var matched, out var rest)
            && (rest.StartsWithSegments("/XactJobs") || rest.StartsWithSegments("/api/XactJobs")))
        {
            context.RequestServices.GetRequiredService<CurrentTenant>().Value = tenant;

            // the dashboard's links start with it
            context.Request.PathBase = context.Request.PathBase.Add(matched);
            context.Request.Path = rest;
            break;
        }
    }

    return next(context);
});

app.UseRouting(); // after the path has changed
app.UseAuthorization();

// the list of the tenants, to choose one
app.MapGet("/tenants", (TenantJobHosts hosts) => Results.Content(
        string.Concat(hosts.Tenants.Select(t =>
            $"<p><a href=\"/tenants/{Uri.EscapeDataString(t.Id)}/XactJobs\">{WebUtility.HtmlEncode(t.Name)}</a></p>")),
        "text/html; charset=utf-8"))
    .RequireAuthorization("JobAdmins");

app.MapXactJobsUI();
```

The order matters: `UseAuthentication` first, so that its redirect to the login page uses the original path, then the tenant, then
`UseRouting`. If the app also sets the tenant of its requests in a middleware, that one has to leave these paths out. And if signing in
itself reads the tenant's database, set `CurrentTenant` from the path before `UseAuthentication`, and only change the path after it.

**The policy decides who sees which tenant.** With the one above, a user who can open one tenant's dashboard can open them all, which is
right for the people who run the app. If the tenants' own users get it too, the policy must also check that the user belongs to
`CurrentTenant`.

using HookRelay.Infrastructure;
using HookRelay.Worker;

var builder = Host.CreateApplicationBuilder(args);

if (!builder.Environment.IsDevelopment())
{
    builder.Logging.AddJsonConsole(o =>
    {
        o.IncludeScopes = true;
        o.UseUtcTimestamp = true;
        o.TimestampFormat = "yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fff'Z'";   // literal separators: culture-independent
    });
}

// Long enough for in-flight deliveries (HTTP timeout 10 s) to finish; the rest are released.
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(30));
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddHookRelayHangfire(builder.Configuration, runServer: true);
builder.Services.AddHostedService<RecurringJobsRegistrar>();
builder.Services.AddOptions<DeliveryWorkerOptions>()
    .Bind(builder.Configuration.GetSection(DeliveryWorkerOptions.SectionName))
    .Validate(o => o.PollIntervalMs > 0 && o.MaxParallelism > 0,
        "Worker:PollIntervalMs and Worker:MaxParallelism must be positive.")
    .ValidateOnStart();
builder.Services.AddHostedService<DeliveryWorker>();

builder.Build().Run();

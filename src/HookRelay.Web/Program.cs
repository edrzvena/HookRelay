using Hangfire;
using HookRelay.Infrastructure;
using HookRelay.Infrastructure.Data.Seed;
using HookRelay.Web.Endpoints;
using HookRelay.Web.Filters;
using HookRelay.Web.Hangfire;
using HookRelay.Web.Middleware;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
if (!builder.Environment.IsDevelopment()) builder.Logging.AddJsonConsole();

builder.Services.AddControllersWithViews(o =>
{
    o.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
    o.Filters.Add<ServiceExceptionFilter>();
});
builder.Services.AddHookRelayHealthChecks();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddHookRelayHangfire(builder.Configuration, runServer: false);

var app = builder.Build();

// Demo data (off unless Seed:DemoEndpoint:Enabled=true, which docker-compose sets).
await using (var scope = app.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<DemoSeeder>().SeedAsync(app.Lifetime.ApplicationStopping);

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseMiddleware<SecurityHeadersMiddleware>();

app.UseRouting();

app.UseAuthorization();

app.MapStaticAssets();

// Closed by default: unless explicitly allowed the dashboard is not mapped at all (GET /hangfire -> 404).
if (app.Configuration.GetValue<bool>("Hangfire:Dashboard:AllowAnonymous"))
    app.MapHangfireDashboard("/hangfire", new DashboardOptions
    {
        Authorization = [new AllowAllDashboardAuthorizationFilter()]
    });

app.MapIngest();

// Plain "Healthy"/"Unhealthy" only; no component details.
app.MapHealthChecks("/health");

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();


app.Run();

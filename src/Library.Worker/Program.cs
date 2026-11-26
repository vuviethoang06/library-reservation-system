using Library.Shared;
using Library.Worker;

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o =>
{
    o.IncludeScopes = true;
    o.UseUtcTimestamp = true;
    o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
});

builder.Services.AddLibraryInfrastructure(builder.Configuration, "library-worker");
builder.Services.AddScoped<ReservationProcessor>();
builder.Services.AddHostedService<ReservationConsumer>();

await builder.Build().RunAsync();

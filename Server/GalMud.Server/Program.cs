using GalMud.Server.Accounts;
using GalMud.Server.Data;
using GalMud.Server.Protocol;
using GalMud.Server.Simulation;
using GalMud.Server.World;
using Npgsql;

// GalMud game server. Clients connect by WebSocket at /ws, send text commands and receive JSON.
// Configuration: ConnectionStrings:GalMud (required), e.g. via the environment variable
// ConnectionStrings__GalMud. Never commit a connection string containing a password.

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("GalMud")
    ?? throw new InvalidOperationException("Connection string 'ConnectionStrings:GalMud' is not configured.");

builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
builder.Services.AddSingleton<AccountStore>();
builder.Services.AddSingleton<WorldStore>();
builder.Services.AddSingleton<BookmarkStore>();

// Simulation (ADR 004): one host runs every active system; XO rules (IOrderRule) are registered here when there are any.
builder.Services.AddSingleton<SimStore>();
builder.Services.AddSingleton<SimulationHost>();
builder.Services.AddSingleton<ILiveShips>(sp => sp.GetRequiredService<SimulationHost>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<SimulationHost>());
builder.Services.AddSingleton<OrderPipeline>();
// Channels (ADR 006): the registry, the source methods, the pump that runs them, and the archive.
builder.Services.AddSingleton<GalMud.Server.Channels.ChannelHub>();
builder.Services.AddSingleton<GalMud.Server.Channels.ChannelSources>();
builder.Services.AddSingleton<GalMud.Server.Channels.ChannelPump>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<GalMud.Server.Channels.ChannelPump>());
builder.Services.AddSingleton<GalMud.Server.Channels.ChannelArchive>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<GalMud.Server.Channels.ChannelArchive>());

var app = builder.Build();

// Load the in-game manual now, so a malformed page stops the server at start rather than at the first MAN.
_ = GalMud.Server.Protocol.Manual.Pages;

await SchemaMigrator.MigrateAsync(app.Services.GetRequiredService<NpgsqlDataSource>());
await TestUsers.SeedIfEnabledAsync(app.Configuration, app.Environment, app.Services.GetRequiredService<AccountStore>(),
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("GalMud.TestUsers"));

app.UseWebSockets();
app.Map("/ws", (HttpContext context, AccountStore accounts, WorldStore world, BookmarkStore bookmarks, SimulationHost sim,
        OrderPipeline orders, ILogger<GameSession> logger, IHostApplicationLifetime lifetime) =>
    WebSocketEndpoint.HandleAsync(context, new GameSession(accounts, world, bookmarks, sim, orders, app.Services.GetRequiredService<GalMud.Server.Channels.ChannelHub>()), logger, lifetime.ApplicationStopping));

app.Run();

/// <summary>Entry point; partial so the test host can reference it.</summary>
public partial class Program;

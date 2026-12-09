using GalMud.Server.Accounts;
using GalMud.Server.Data;
using GalMud.Server.Protocol;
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

var app = builder.Build();

await SchemaMigrator.MigrateAsync(app.Services.GetRequiredService<NpgsqlDataSource>());
await TestUsers.SeedIfEnabledAsync(app.Configuration, app.Environment, app.Services.GetRequiredService<AccountStore>(),
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("GalMud.TestUsers"));

app.UseWebSockets();
app.Map("/ws", (HttpContext context, AccountStore accounts, WorldStore world, ILogger<GameSession> logger) =>
    WebSocketEndpoint.HandleAsync(context, new GameSession(accounts, world), logger));

app.Run();

/// <summary>Entry point; partial so the test host can reference it.</summary>
public partial class Program;

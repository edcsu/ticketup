using Microsoft.Extensions.Configuration;

// Starts everything for local work and opens a dashboard. Optional: the README shows how to run each part by hand.
var builder = DistributedApplication.CreateBuilder(args);

// The API looks for a connection string called "Database", so that's the name here too.
const string databaseName = "Database";

// Set ConnectionStrings:Database to use your own Postgres. Then you don't need Docker.
IResourceBuilder<IResourceWithConnectionString> database = builder.Configuration.GetConnectionString(databaseName) is { Length: > 0 }
    ? builder.AddConnectionString(databaseName)
    : builder.AddPostgres("postgres").WithImageTag("16-alpine").WithDataVolume("ticketup-aspire-postgres").AddDatabase(databaseName, "ticketup");

// No Aspire proxy in front of the API and the web app. It would hide who is calling, and everyone would share one rate limit.
var api = builder.AddDotnetProject("api", "../TicketUp.Web/TicketUp.Web.csproj")
    .WithEndpoint("http", endpoint => endpoint.IsProxied = false)
    .WithReference(database)
    .WaitFor(database)
    .WithHttpHealthCheck("/health");

builder.AddJavaScriptApp("web", "../../../web", "dev")
    .WithHttpEndpoint(port: 3000, env: "PORT", isProxied: false)
    .WithEnvironment("API_URL", api.GetEndpoint("http"))
    .WaitFor(api);

// Press start on the dashboard to fill a fresh database with people, events and sales.
builder.AddNodeApp("demo-data", "../../../demo", "seed.mjs")
    .WithEnvironment("API_URL", api.GetEndpoint("http"))
    .WaitFor(api)
    .WithExplicitStart();

builder.Build().Run();

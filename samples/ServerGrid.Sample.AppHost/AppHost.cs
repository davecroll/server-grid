var builder = DistributedApplication.CreateBuilder(args);

// Postgres in a container; data persists in a named volume, so the 100k-row seed only runs once.
var postgres = builder.AddPostgres("postgres")
    .WithDataVolume("servergrid-sample-pgdata")
    .WithLifetime(ContainerLifetime.Persistent);
var tradesDb = postgres.AddDatabase("tradesdb");

// ASP.NET: grid HTTP API (for Next.js) + Blazor Interactive Server pages. Seeds the database on first start.
var api = builder.AddDotnetProject("api", "../ServerGrid.Sample.Api/ServerGrid.Sample.Api.csproj")
    .WithReference(tradesDb)
    .WaitFor(tradesDb)
    .WithExternalHttpEndpoints()
    .WithUrlForEndpoint("http", _ => new() { Url = "/scalar", DisplayText = "API reference (Scalar)" });

// Next.js + AG Grid Enterprise. Calls /api/grids on its own origin; Next rewrites those to the API.
var web = builder.AddNextJsApp("web", "../sample-web")
    .WithEnvironment("API_URL", api.GetEndpoint("http"))
    .WithEnvironment("BLAZOR_URL", api.GetEndpoint("http"))
    .WaitFor(api)
    .WithExternalHttpEndpoints();

api.WithEnvironment("WEB_URL", web.GetEndpoint("http"));

builder.Build().Run();

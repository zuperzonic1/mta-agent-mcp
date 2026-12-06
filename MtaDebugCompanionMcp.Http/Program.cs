using MtaDebugCompanionMcp.Common;
using MtaDebugCompanionMcp.Common.Configuration;
using MtaDebugCompanionMcp.Common.Tools;

var builder = WebApplication.CreateBuilder(args);

builder.Configuration.AddJsonFile("appsettings.local.json", optional: true, reloadOnChange: true);

var options = new MtaDebugCompanionOptions
{
    ServerHost = builder.Configuration["serverHost"] ?? "http://127.0.0.1:22005",
    ApiKey = builder.Configuration["apiKey"] ?? "default",
    ServerLogPath = builder.Configuration["serverLogPath"],
    RequestTimeoutSeconds = int.TryParse(builder.Configuration["requestTimeoutSeconds"], out var timeout)
        ? timeout
        : 20
};

builder.Services.AddMtaDebugCompanionMcpServices(options);

builder.Services
    .AddMcpServer()
    .WithToolsFromAssembly(typeof(MtaDebugCompanionTools).Assembly)
    .WithHttpTransport(x =>
    {
        x.Stateless = true;
    });

var app = builder.Build();

app.MapMcp("/");
app.Run();

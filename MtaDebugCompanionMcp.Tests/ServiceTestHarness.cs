using System.Net;
using System.Text;
using System.Text.Json;
using MtaDebugCompanionMcp.Common.Clients;
using MtaDebugCompanionMcp.Common.Configuration;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Tests;

internal static class ServiceTestHarness
{
    /// <summary>Wraps the Lua result string the way MTA's httpRun export does.</summary>
    internal static string RunPayload(string payloadJson) =>
        JsonSerializer.Serialize(new[] { $"Command results: {payloadJson} [string]" });

    /// <summary>Wraps a raw export result (for example the debug log array).</summary>
    internal static string RawPayload(string payloadJson) =>
        JsonSerializer.Serialize(new[] { payloadJson });

    internal static MtaDebugService Service(Func<HttpRequestMessage, string> respond)
    {
        var options = new MtaDebugCompanionOptions
        {
            ServerHost = "http://127.0.0.1:22005",
            ApiKey = "test-api-key"
        };
        var http = new HttpClient(new FakeHandler(respond))
        {
            BaseAddress = new Uri(options.ServerHost)
        };
        return new MtaDebugService(new MtaServerDebugClient(http, options), new ServerLogReader(options));
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(respond(request), Encoding.UTF8, "application/json")
            };

            return Task.FromResult(response);
        }
    }
}


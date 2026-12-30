using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Reelshelf.Test.FeatureFlags;

/// <summary>FeatBit's evaluation server on a loopback port, as far as the SDK and the snapshot use it.</summary>
internal sealed class FakeEvaluationServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentBag<WebSocket> _connections = [];
    private int _refusals;

    private FakeEvaluationServer(WebApplication app)
    {
        _app = app;
    }

    /// <summary>What a sync and <c>latest-all</c> both answer with.</summary>
    public required string Flags { get; set; }

    /// <summary>Refuses connections as FeatBit does for a wrong secret.</summary>
    public bool RefusesSecret { get; private set; }

    /// <summary>New connections refused, not counting the ones already open when it began refusing.</summary>
    public int Refusals => _refusals;

    public string? SeenAuthorization { get; private set; }

    public Uri HttpUri => new(_app.Urls.First());

    public Uri WebSocketUri => new UriBuilder(HttpUri) { Scheme = "ws" }.Uri;

    public static async Task<FakeEvaluationServer> StartAsync(string flags, bool refusesSecret = false)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        WebApplication app = builder.Build();
        FakeEvaluationServer server = new(app) { Flags = flags, RefusesSecret = refusesSecret };
        app.UseWebSockets();
        app.Map("/streaming", server.Stream);
        app.MapGet("/api/public/sdk/server/latest-all", (HttpContext http) =>
        {
            server.SeenAuthorization = http.Request.Headers.Authorization;
            return Results.Text(server.Flags, "application/json");
        });
        await app.StartAsync();
        return server;
    }

    /// <summary>Changes the flags and tells every connected client.</summary>
    public async Task PushAsync(string flags)
    {
        Flags = flags;
        foreach (WebSocket connection in _connections)
        {
            await SendFlags(connection);
        }
    }

    /// <summary>Starts refusing the secret, on the connections already open too.</summary>
    public async Task RefuseSecretAsync()
    {
        RefusesSecret = true;
        foreach (WebSocket connection in _connections)
        {
            await Refuse(connection);
        }
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private async Task Stream(HttpContext http)
    {
        using WebSocket connection = await http.WebSockets.AcceptWebSocketAsync();
        if (RefusesSecret)
        {
            await Refuse(connection);
            Interlocked.Increment(ref _refusals);
            return;
        }

        byte[] buffer = new byte[4096];
        try
        {
            while (true)
            {
                WebSocketReceiveResult received =
                    await connection.ReceiveAsync(buffer, _app.Lifetime.ApplicationStopping);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    await connection.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                    return;
                }

                if (Encoding.UTF8.GetString(buffer, 0, received.Count).Contains("data-sync"))
                {
                    // Before answering, so a push that follows the sync reaches it.
                    _connections.Add(connection);
                    await SendFlags(connection);
                }
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or WebSocketException)
        {
            // Stopped, or the client went away without closing.
        }
    }

    private static Task Refuse(WebSocket connection) => connection.CloseOutputAsync((WebSocketCloseStatus)4003,
        "invalid request, close by server", CancellationToken.None);

    private Task SendFlags(WebSocket connection) => connection.SendAsync(Encoding.UTF8.GetBytes(Flags),
        WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
}

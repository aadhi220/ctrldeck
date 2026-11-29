using CtrlDeck.Protocol;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Microsoft.Net.Http.Headers;

namespace CtrlDeck.Hub;

/// <summary>Builds the hub web app. Program uses it with Kestrel; tests use it with TestServer.</summary>
public static class HubApp
{
    public static WebApplication Create(HubSettings settings, HubOptions options, Action<WebApplicationBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole(o =>
        {
            o.SingleLine = true;
            o.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
        });
        builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Information);

        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<HubCore>();
        configure?.Invoke(builder);

        var app = builder.Build();
        var hub = app.Services.GetRequiredService<HubCore>();   // loads the stored config now, not on first request

        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.Zero });   // protocol-level ping/pong instead

        app.MapGet("/healthz", () => Results.Text("ok"));
        app.Map("/ws/ui", ctx => AcceptAsync(ctx, hub, ClientRole.Ui));
        app.Map("/ws/agent", ctx => AcceptAsync(ctx, hub, ClientRole.Agent));

        var uiDir = Path.GetFullPath(settings.ResolvedUiDir);
        if (File.Exists(Path.Combine(uiDir, "index.html")))
        {
            var files = new PhysicalFileProvider(uiDir);
            var staticOptions = new StaticFileOptions { FileProvider = files, OnPrepareResponse = SetCacheHeaders };
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
            app.UseStaticFiles(staticOptions);
            app.MapFallbackToFile("index.html", staticOptions);   // SPA fallback
            app.Logger.ServingUi(uiDir);
        }
        else
        {
            app.Logger.NoUi(uiDir);
            app.MapFallback(() => Results.Text("CtrlDeck UI is not installed", statusCode: StatusCodes.Status404NotFound));
        }

        return app;
    }

    private static void SetCacheHeaders(StaticFileResponseContext ctx)
    {
        // hashed asset names can be cached forever; index.html must always be fresh after an update
        var name = ctx.File.Name;
        ctx.Context.Response.Headers[HeaderNames.CacheControl] =
            name.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ? "no-cache" : "public, max-age=31536000, immutable";
    }

    private static async Task AcceptAsync(HttpContext ctx, HubCore hub, ClientRole role)
    {
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            await ctx.Response.WriteAsync("WebSocket endpoint").ConfigureAwait(false);
            return;
        }

        using var ws = await ctx.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        await hub.HandleAsync(ws, role, ctx.RequestAborted).ConfigureAwait(false);
    }
}

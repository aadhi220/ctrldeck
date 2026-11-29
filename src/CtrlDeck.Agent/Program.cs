using CtrlDeck.Agent.Tray;
using CtrlDeck.Agent.Util;

namespace CtrlDeck.Agent;

internal static class Program
{
    private const string MutexName = @"Local\CtrlDeck.Agent";

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Any(a => a.Equals("--diagnose", StringComparison.OrdinalIgnoreCase)))
            return Diagnose.Run(args);

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var first);
        if (!first) return 0; // already running

        Log.Initialize(AgentSettings.LogDir);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("unhandled exception", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Warn("unobserved task exception", e.Exception.GetBaseException());
            e.SetObserved();
        };

        AgentSettings settings;
        try
        {
            settings = AgentSettings.Load(createIfMissing: true);
        }
        catch (Exception ex)
        {
            Log.Error("agent.json is unreadable; using defaults", ex);
            settings = new AgentSettings();
        }

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error("UI thread exception", e.Exception);

        using var host = new AgentHost(settings);
        using var tray = new TrayApp(host, settings);
        host.Start();
        Application.Run(tray);
        Log.Info("agent stopped");
        Log.Shutdown();
        return 0;
    }
}

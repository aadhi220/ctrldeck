using System.Net.NetworkInformation;
using System.Reflection;
using CtrlDeck.Agent.Actions;
using CtrlDeck.Agent.Audio;
using CtrlDeck.Agent.Config;
using CtrlDeck.Agent.Connection;
using CtrlDeck.Agent.Input;
using CtrlDeck.Agent.Media;
using CtrlDeck.Agent.State;
using CtrlDeck.Agent.Stats;
using CtrlDeck.Agent.Util;
using Microsoft.Win32;

namespace CtrlDeck.Agent;

/// <summary>Wires the providers, config watcher, action runner and hub connection together.</summary>
internal sealed class AgentHost : IDisposable
{
    public static readonly TimeSpan StatsInterval = TimeSpan.FromSeconds(2);

    private readonly AgentSettings _settings;
    private readonly ITimer _statsTimer;
    private readonly ITimer _networkDebounce;
    private readonly FileConfigSource _configSource;

    public AgentHost(AgentSettings settings)
    {
        _settings = settings;
        Version = AgentVersion();
        State = new StateAggregator(TimeProvider.System);
        var input = new SendInputExecutor();
        var shell = new ShellExecutor();
        Audio = new AudioService(State.Update);
        Media = new MediaService(State.Update, input);
        Foreground = new ForegroundWatcher(State.Update);
        Stats = new StatsService(settings.GpuStats ?? true);
        Runner = new ActionRunner(new ActionDispatcher(new ActionExecutors(input, shell, Media, Audio, shell), TimeProvider.System));
        _configSource = new FileConfigSource(settings.ConfigPath);
        Config = new ConfigWatcher(_configSource, TimeProvider.System);
        Hub = new HubClient(() => AgentSettings.Load(createIfMissing: false), State, Config, Runner, Version);
        Config.Valid += c =>
        {
            Log.Info($"config valid ({c.Pages.Count} pages); pushing");
            Hub.PushConfig(c);
        };
        _statsTimer = TimeProvider.System.CreateTimer(_ => SampleStats(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _networkDebounce = TimeProvider.System.CreateTimer(_ => Hub.NetworkChanged(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public string Version { get; }
    public StateAggregator State { get; }
    public AudioService Audio { get; }
    public MediaService Media { get; }
    public ForegroundWatcher Foreground { get; }
    public StatsService Stats { get; }
    public ActionRunner Runner { get; }
    public ConfigWatcher Config { get; }
    public HubClient Hub { get; }

    public static string AgentVersion()
    {
        var v = typeof(AgentHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var plus = v.IndexOf('+', StringComparison.Ordinal);
        return plus > 0 ? v[..plus] : v;
    }

    public void Start()
    {
        Log.Info($"CtrlDeck agent {Version} starting; hub {_settings.HubUrl}; config {_settings.ConfigPath}");
        Audio.Start();
        Foreground.Start();
        _ = Task.Run(Media.StartAsync);
        SampleStats();
        _statsTimer.Change(StatsInterval, StatsInterval);
        Config.Reload();
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        Hub.Start();
    }

    private void SampleStats()
    {
        try
        {
            State.Update(new Protocol.StatePatch { Stats = Stats.Sample() });
            Foreground.Poll(); // picks up title changes without a name-change hook
        }
        catch (Exception ex)
        {
            Log.Warn("stats sample failed", ex);
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        Log.Info("resumed from sleep");
        Audio.Invalidate();
        _ = Media.UpdateAsync();
        Hub.ReconnectNow("resume from sleep");
    }

    private void OnNetworkChanged(object? sender, EventArgs e) =>
        _networkDebounce.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);

    public void Dispose()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        _statsTimer.Dispose();
        _networkDebounce.Dispose();
        Hub.Dispose();
        Runner.Dispose();
        Config.Dispose();
        _configSource.Dispose();
        Foreground.Dispose();
        Media.Dispose();
        Audio.Dispose();
        Stats.Dispose();
        State.Dispose();
    }
}

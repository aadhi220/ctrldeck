using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using CtrlDeck.Agent.Connection;
using CtrlDeck.Agent.Interop;
using CtrlDeck.Agent.Util;

namespace CtrlDeck.Agent.Tray;

/// <summary>Tray icon: status, Reload config, Open config, Open logs, Quit.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly AgentHost _host;
    private readonly AgentSettings _settings;
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _status;
    private readonly SynchronizationContext _ui;
    private readonly Dictionary<HubStatus, Icon> _icons = [];

    public TrayApp(AgentHost host, AgentSettings settings)
    {
        _host = host;
        _settings = settings;
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        _status = new ToolStripMenuItem("Starting…") { Enabled = false };
        var menu = new ContextMenuStrip();
        menu.Items.Add(_status);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Reload config", null, (_, _) => Task.Run(_host.Config.Reload));
        menu.Items.Add("Open config", null, (_, _) => ShellOpen(_settings.ConfigPath));
        menu.Items.Add("Open logs", null, (_, _) => ShellOpen(AgentSettings.LogDir));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => ExitThread());

        foreach (var s in Enum.GetValues<HubStatus>()) _icons[s] = MakeIcon(s);
        _icon = new NotifyIcon { ContextMenuStrip = menu, Visible = true, Icon = _icons[HubStatus.Disconnected], Text = "CtrlDeck" };

        host.Hub.StatusChanged += (s, d) => _ui.Post(_ => ShowStatus(s, d), null);
        host.Hub.ConfigRejected += m => _ui.Post(_ => Balloon("Hub rejected deck.json", m, ToolTipIcon.Error), null);
        host.Config.Invalid += errors => _ui.Post(_ => Balloon("deck.json has errors", string.Join("\n", errors.Take(3)) + (errors.Count > 3 ? $"\n(+{errors.Count - 3} more)" : ""), ToolTipIcon.Warning), null);
        ShowStatus(host.Hub.Status, host.Hub.StatusDetail);
        if (!settings.IsConfigured)
            Balloon("CtrlDeck not configured", $"Put the hub token into {AgentSettings.SettingsPath}", ToolTipIcon.Info);
    }

    private void ShowStatus(HubStatus status, string? detail)
    {
        var text = status switch
        {
            HubStatus.Connected => "Connected",
            HubStatus.Connecting => "Connecting…",
            HubStatus.NotConfigured => "Not configured",
            _ => "Disconnected",
        };
        if (!string.IsNullOrEmpty(detail) && status != HubStatus.Connected) text += $" ({detail})";
        _status.Text = text;
        _icon.Icon = _icons[status];
        var tip = $"CtrlDeck: {text}";
        _icon.Text = tip.Length > 127 ? tip[..127] : tip;
    }

    private void Balloon(string title, string text, ToolTipIcon icon)
    {
        Log.Info($"notify: {title}: {text.Replace('\n', ' ')}");
        _icon.ShowBalloonTip(8000, title, text.Length > 250 ? text[..250] : text, icon);
    }

    private void ShellOpen(string path)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Balloon("Cannot open", $"{path}: {ex.Message}", ToolTipIcon.Error);
        }
    }

    /// <summary>A rounded square with a status colour: green connected, amber connecting, grey not configured, red down.</summary>
    private static Icon MakeIcon(HubStatus status)
    {
        var color = status switch
        {
            HubStatus.Connected => Color.FromArgb(46, 160, 67),
            HubStatus.Connecting => Color.FromArgb(210, 153, 34),
            HubStatus.NotConfigured => Color.FromArgb(130, 130, 130),
            _ => Color.FromArgb(200, 55, 55),
        };
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = new GraphicsPath();
            const int r = 8;
            path.AddArc(1, 1, r * 2, r * 2, 180, 90);
            path.AddArc(31 - r * 2, 1, r * 2, r * 2, 270, 90);
            path.AddArc(31 - r * 2, 31 - r * 2, r * 2, r * 2, 0, 90);
            path.AddArc(1, 31 - r * 2, r * 2, r * 2, 90, 90);
            path.CloseFigure();
            using var fill = new SolidBrush(Color.FromArgb(32, 34, 40));
            g.FillPath(fill, path);
            // a 3x2 grid of keys, the deck's shape
            using var key = new SolidBrush(color);
            for (var row = 0; row < 2; row++)
                for (var col = 0; col < 3; col++)
                    g.FillRectangle(key, 6 + col * 7, 9 + row * 8, 5, 6);
        }
        var handle = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            Win32.DestroyIcon(handle);
        }
    }

    protected override void ExitThreadCore()
    {
        Log.Info("quit from tray");
        _icon.Visible = false;
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _icon.Dispose();
            foreach (var i in _icons.Values) i.Dispose();
        }
        base.Dispose(disposing);
    }
}

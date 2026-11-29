using System.Text.RegularExpressions;

namespace CtrlDeck.Protocol;

/// <summary>
/// Checks a config beyond what JSON parsing guarantees. Used by the agent before pushing
/// and by the hub before accepting, so a bad edit never replaces a working layout.
/// </summary>
public static partial class ConfigValidator
{
    public static IReadOnlyList<string> Validate(DeckConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var errors = new List<string>();

        if (config.Version != 1) errors.Add($"version must be 1 (got {config.Version})");
        if (config.Pages.Count == 0) errors.Add("at least one page is required");

        var pageIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in config.Pages)
        {
            if (string.IsNullOrWhiteSpace(p.Id)) errors.Add("a page has an empty id");
            else if (!pageIds.Add(p.Id)) errors.Add($"duplicate page id '{p.Id}'");
        }

        if (!pageIds.Contains(config.DefaultPage)) errors.Add($"defaultPage '{config.DefaultPage}' does not exist");

        foreach (var pr in config.Profiles)
        {
            if (string.IsNullOrWhiteSpace(pr.Process)) errors.Add("a profile has an empty process");
            if (!pageIds.Contains(pr.Page)) errors.Add($"profile '{pr.Process}' points to missing page '{pr.Page}'");
        }

        var s = config.Settings;
        if (s.IdleBrightness is < 0 or > 1) errors.Add("settings.idleBrightness must be 0..1");
        if (s.IdleDimSeconds < 0) errors.Add("settings.idleDimSeconds must be >= 0");
        if (s.HoldMs is < 150 or > 5000) errors.Add("settings.holdMs must be 150..5000");
        if (s.DoubleTapMs is < 100 or > 1000) errors.Add("settings.doubleTapMs must be 100..1000");
        if (s.Night is { } n)
        {
            if (!TimeRegex().IsMatch(n.From) || !TimeRegex().IsMatch(n.To)) errors.Add("settings.night from/to must be HH:mm");
            if (n.Brightness is < 0 or > 1) errors.Add("settings.night.brightness must be 0..1");
        }

        foreach (var page in config.Pages)
            ValidatePage(page, pageIds, errors);

        return errors;
    }

    private static void ValidatePage(Page page, HashSet<string> pageIds, List<string> errors)
    {
        var where = $"page '{page.Id}'";
        if (page.Parent is { } parent && !pageIds.Contains(parent)) errors.Add($"{where}: parent '{parent}' does not exist");

        var keyIds = new HashSet<string>(StringComparer.Ordinal);
        var cells = new Dictionary<(int, int), string>();
        foreach (var k in page.Keys)
        {
            var kw = $"{where} key '{k.Id}'";
            if (string.IsNullOrWhiteSpace(k.Id)) { errors.Add($"{where}: a key has an empty id"); continue; }
            if (!keyIds.Add(k.Id)) errors.Add($"{where}: duplicate key id '{k.Id}'");

            var cs = k.ColSpan ?? 1;
            var rs = k.RowSpan ?? 1;
            if (k.Row < 0 || k.Col < 0 || cs < 1 || rs < 1 || k.Row + rs > Page.Rows || k.Col + cs > Page.Columns)
            {
                errors.Add($"{kw}: must fit the {Page.Columns}x{Page.Rows} grid (row {k.Row}, col {k.Col}, span {cs}x{rs})");
                continue;
            }
            for (var r = k.Row; r < k.Row + rs; r++)
                for (var c = k.Col; c < k.Col + cs; c++)
                    if (!cells.TryAdd((r, c), k.Id)) errors.Add($"{kw}: overlaps key '{cells[(r, c)]}' at row {r}, col {c}");

            if (k.Toggle is not null && (k.Action is not null))
                errors.Add($"{kw}: use either toggle or action, not both");
            if (k.Widget is null && k.Action is null && k.Toggle is null && k.Hold is null && k.DoubleTap is null)
                errors.Add($"{kw}: needs an action, toggle or widget");

            foreach (var a in new[] { k.Action, k.Hold, k.DoubleTap, k.Toggle?.On, k.Toggle?.Off })
                if (a is not null) ValidateAction(a, kw, pageIds, errors, depth: 0);
        }

        var controlIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in page.Strip ?? [])
        {
            if (!controlIds.Add(c.Id) || keyIds.Contains(c.Id)) errors.Add($"{where}: duplicate control id '{c.Id}'");
            if (c is SliderControl sl && sl.Target != "master" && !sl.Target.StartsWith("app:", StringComparison.Ordinal))
                errors.Add($"{where} slider '{c.Id}': target must be 'master' or 'app:<process.exe>'");
        }
    }

    private static void ValidateAction(DeckAction a, string where, HashSet<string> pageIds, List<string> errors, int depth)
    {
        switch (a)
        {
            case HotkeyAction h when string.IsNullOrWhiteSpace(h.Keys):
                errors.Add($"{where}: hotkey needs keys"); break;
            case OpenAction o when string.IsNullOrWhiteSpace(o.Target):
                errors.Add($"{where}: open needs a target"); break;
            case TextAction t when string.IsNullOrEmpty(t.Text):
                errors.Add($"{where}: text needs text"); break;
            case RunAction r when string.IsNullOrWhiteSpace(r.Command):
                errors.Add($"{where}: run needs a command"); break;
            case PageAction p when !pageIds.Contains(p.Page):
                errors.Add($"{where}: page action points to missing page '{p.Page}'"); break;
            case DelayAction d when depth == 0:
                errors.Add($"{where}: delay is only allowed inside multi"); break;
            case DelayAction d when d.Ms is < 0 or > 60000:
                errors.Add($"{where}: delay must be 0..60000 ms"); break;
            case VolumeAction v when v.Target != "master" && !v.Target.StartsWith("app:", StringComparison.Ordinal):
                errors.Add($"{where}: volume target must be 'master' or 'app:<process.exe>'"); break;
            case VolumeAction v when v.Command == VolumeCommand.Set && v.Value is null or < 0 or > 1:
                errors.Add($"{where}: volume set needs value 0..1"); break;
            case AudioOutputAction ao when string.IsNullOrWhiteSpace(ao.Device):
                errors.Add($"{where}: audioOutput needs a device"); break;
            case MultiAction m:
                if (m.Steps.Count == 0) errors.Add($"{where}: multi needs steps");
                if (depth >= 3) errors.Add($"{where}: multi nested too deep");
                foreach (var step in m.Steps) ValidateAction(step, where, pageIds, errors, depth + 1);
                break;
        }
    }

    [GeneratedRegex(@"^([01]\d|2[0-3]):[0-5]\d$")]
    private static partial Regex TimeRegex();
}

using CtrlDeck.Protocol;

namespace CtrlDeck.Hub;

/// <summary>Page navigation and per-app profile rules (PROTOCOL.md §7). Pure functions.</summary>
public static class Navigator
{
    public const string BackPageId = "back";

    public static View Initial(DeckConfig? config) => new(config?.DefaultPage ?? "", [], ViewReason.Default);

    /// <summary>Manual navigation. Returns null when the page does not exist.</summary>
    public static View? Select(DeckConfig config, View view, string pageId)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(view);
        if (pageId == BackPageId) return Back(config, view);

        var page = Find(config, pageId);
        if (page is null) return null;
        if (page.Id == view.PageId) return view with { Reason = ViewReason.Manual };

        // a folder remembers where it was opened from; a top-level page starts a fresh stack
        IReadOnlyList<string> stack = page.Parent is null ? [] : [.. view.FolderStack, view.PageId];
        return new View(page.Id, stack, ViewReason.Manual);
    }

    /// <summary>Leaves a folder: pops the stack, else goes to the page's parent, else the default page.</summary>
    public static View Back(DeckConfig config, View view)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(view);
        if (view.FolderStack.Count > 0)
            return new View(view.FolderStack[^1], [.. view.FolderStack.Take(view.FolderStack.Count - 1)], ViewReason.Manual);

        var parent = Find(config, view.PageId)?.Parent;
        return new View(parent ?? config.DefaultPage, [], ViewReason.Manual);
    }

    /// <summary>
    /// Foreground process changed. Matching profile → its page; otherwise back to the default page
    /// only if the current view came from a profile. Returns null when the view stays.
    /// </summary>
    public static View? OnForegroundChanged(DeckConfig config, View view, string? oldProcess, string newProcess)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(view);
        if (string.Equals(oldProcess ?? "", newProcess, StringComparison.OrdinalIgnoreCase)) return null;

        var profile = config.Profiles.FirstOrDefault(p => string.Equals(p.Process, newProcess, StringComparison.OrdinalIgnoreCase));
        if (profile is not null && Find(config, profile.Page) is not null)
        {
            var next = new View(profile.Page, [], ViewReason.Profile);
            return SameView(next, view) ? null : next;
        }

        if (view.Reason == ViewReason.Profile)
            return new View(config.DefaultPage, [], ViewReason.Default);
        return null;
    }

    /// <summary>After a config change: keep the view if its page still exists, drop vanished folder entries.</summary>
    public static View Reconcile(DeckConfig? config, View view)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (config is null) return view;
        if (Find(config, view.PageId) is null) return Initial(config);
        var stack = view.FolderStack.Where(id => Find(config, id) is not null).ToList();
        return stack.Count == view.FolderStack.Count ? view : view with { FolderStack = stack };
    }

    public static Page? Find(DeckConfig config, string pageId)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.Pages.FirstOrDefault(p => p.Id == pageId);
    }

    public static bool SameView(View a, View b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return a.PageId == b.PageId && a.Reason == b.Reason && a.FolderStack.SequenceEqual(b.FolderStack);
    }
}

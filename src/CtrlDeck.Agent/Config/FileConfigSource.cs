using CtrlDeck.Agent.Util;

namespace CtrlDeck.Agent.Config;

/// <summary>deck.json on disk, watched with a FileSystemWatcher on its folder (survives atomic saves that replace the file).</summary>
internal sealed class FileConfigSource : IConfigFileSource
{
    private readonly string _fileName;
    private FileSystemWatcher? _watcher;

    public FileConfigSource(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        _fileName = System.IO.Path.GetFileName(Path);
        CreateWatcher();
    }

    public string Path { get; }

    public event Action? Changed;

    public string ReadAllText()
    {
        using var fs = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd();
    }

    private void CreateWatcher()
    {
        var dir = System.IO.Path.GetDirectoryName(Path);
        if (dir is null || !Directory.Exists(dir))
        {
            Log.Warn($"config folder missing: {dir}");
            return;
        }
        var w = new FileSystemWatcher(dir)
        {
            // watch the folder, not just the file: editors write a temp file and rename it over
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
            IncludeSubdirectories = false,
        };
        w.Changed += OnFsEvent;
        w.Created += OnFsEvent;
        w.Renamed += (_, e) =>
        {
            if (IsOurs(e.Name) || IsOurs(e.OldName)) Changed?.Invoke();
        };
        w.Error += (_, e) =>
        {
            Log.Warn("config watcher error; recreating", e.GetException());
            _watcher?.Dispose();
            CreateWatcher();
            Changed?.Invoke();
        };
        w.EnableRaisingEvents = true;
        _watcher = w;
    }

    private void OnFsEvent(object sender, FileSystemEventArgs e)
    {
        if (IsOurs(e.Name)) Changed?.Invoke();
    }

    private bool IsOurs(string? name) => string.Equals(name, _fileName, StringComparison.OrdinalIgnoreCase);

    public void Dispose() => _watcher?.Dispose();
}

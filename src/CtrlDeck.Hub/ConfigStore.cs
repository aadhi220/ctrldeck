using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CtrlDeck.Protocol;

namespace CtrlDeck.Hub;

/// <summary>Keeps the last good config on disk (dataDir/deck.json) so the deck works with the PC off.</summary>
public sealed class ConfigStore(string dataDir, ILogger logger)
{
    public string FilePath { get; } = Path.Combine(dataDir, "deck.json");

    /// <summary>SHA-256 (lower-case hex) of the canonical JSON: compact, DeckJson property order.</summary>
    public static string Hash(DeckConfig config)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(config, DeckJson.Options);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    public DeckConfig? Load()
    {
        if (!File.Exists(FilePath))
        {
            logger.NoStoredConfig(FilePath);
            return null;
        }

        try
        {
            var cfg = JsonSerializer.Deserialize<DeckConfig>(File.ReadAllText(FilePath), DeckJson.Options);
            if (cfg is null) return null;
            var errors = ConfigValidator.Validate(cfg);
            if (errors.Count > 0)
            {
                logger.StoredConfigInvalid(FilePath, errors);
                return null;
            }

            var hash = Hash(cfg);
            logger.StoredConfigLoaded(FilePath, cfg.Pages.Count, hash);
            return cfg;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            logger.StoredConfigUnreadable(FilePath, e.Message);
            return null;
        }
    }

    /// <summary>Atomic write: temp file in the same folder, then rename over the old one.</summary>
    public bool Save(DeckConfig config)
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            var tmp = FilePath + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(config, DeckJson.Indented)));
                fs.Flush(flushToDisk: true);
            }

            File.Move(tmp, FilePath, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.PersistFailed(FilePath, e.Message);
            return false;
        }
    }
}

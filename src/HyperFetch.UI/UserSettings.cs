using System.IO;
using System.Text.Json;
using HyperFetch.Core.Torrents;
using HyperFetch.Downloads;

namespace HyperFetch.UI;

public sealed record UserSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string DownloadDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Downloads",
        "HyperFetch");

    public string TorrentDestinationDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Downloads",
        "HyperFetch",
        "Torrents");

    public int MaxConcurrentDownloads { get; set; } = 2;

    public int MaxConnections { get; set; } = 8;

    public int GlobalMaxDownloadMegabytesPerSecond { get; set; }

    public bool EnableDht { get; set; } = true;

    public bool EnablePeerExchange { get; set; } = true;

    public string OllamaBaseUrl { get; set; } = "http://127.0.0.1:11434";

    public string OllamaModel { get; set; } = "llama3.2:1b";

    public static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "HyperFetch",
        "settings.json");

    public static UserSettings Load()
    {
        if (!File.Exists(SettingsPath))
        {
            var defaults = new UserSettings();
            defaults.Save();
            return defaults;
        }

        var settings = JsonSerializer.Deserialize<UserSettings>(
            File.ReadAllText(SettingsPath),
            JsonOptions) ?? throw new InvalidDataException("Le fichier settings.json est vide.");
        settings.Validate();
        return settings;
    }

    public void Save()
    {
        Validate();
        var directory = Path.GetDirectoryName(SettingsPath)
            ?? throw new InvalidOperationException("Le dossier des paramètres est introuvable.");
        Directory.CreateDirectory(directory);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, JsonOptions));
    }

    public HttpDownloadOptions CreateDownloadOptions() => new()
    {
        MaxConcurrentDownloads = MaxConcurrentDownloads,
        MaxConnections = MaxConnections,
        GlobalMaxDownloadBytesPerSecond = checked((long)GlobalMaxDownloadMegabytesPerSecond * 1024 * 1024)
    };

    public TorrentNetworkOptions CreateTorrentNetworkOptions() =>
        new(EnableDht, EnablePeerExchange,
            checked((long)GlobalMaxDownloadMegabytesPerSecond * 1024 * 1024));

    private void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(DownloadDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(TorrentDestinationDirectory);
        if (MaxConcurrentDownloads is < 1 or > 32)
        {
            throw new InvalidDataException("MaxConcurrentDownloads doit être compris entre 1 et 32.");
        }

        if (MaxConnections is < 1 or > 64)
        {
            throw new InvalidDataException("MaxConnections doit être compris entre 1 et 64.");
        }

        if (GlobalMaxDownloadMegabytesPerSecond is < 0 or > 10000)
        {
            throw new InvalidDataException(
                "GlobalMaxDownloadMegabytesPerSecond doit être compris entre 0 et 10000.");
        }

        if (!Uri.TryCreate(OllamaBaseUrl, UriKind.Absolute, out var ollamaUri) ||
            (ollamaUri.Scheme != Uri.UriSchemeHttp && ollamaUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidDataException("OllamaBaseUrl doit être une adresse HTTP ou HTTPS.");
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(OllamaModel);

        _ = Path.GetFullPath(DownloadDirectory);
        _ = Path.GetFullPath(TorrentDestinationDirectory);
    }
}

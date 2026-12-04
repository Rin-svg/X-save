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

    public string DownloadDirectory { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Downloads",
        "HyperFetch");

    public int MaxConcurrentDownloads { get; init; } = 2;

    public int MaxConnections { get; init; } = 8;

    public bool EnableDht { get; set; } = true;

    public bool EnablePeerExchange { get; set; } = true;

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
        MaxConnections = MaxConnections
    };

    public TorrentNetworkOptions CreateTorrentNetworkOptions() =>
        new(EnableDht, EnablePeerExchange);

    private void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(DownloadDirectory);
        if (MaxConcurrentDownloads is < 1 or > 32)
        {
            throw new InvalidDataException("MaxConcurrentDownloads doit être compris entre 1 et 32.");
        }

        if (MaxConnections is < 1 or > 64)
        {
            throw new InvalidDataException("MaxConnections doit être compris entre 1 et 64.");
        }

        _ = Path.GetFullPath(DownloadDirectory);
    }
}

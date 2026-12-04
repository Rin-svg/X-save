using System.IO;
using System.Net.Http;
using System.Net;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using HyperFetch.Core;
using HyperFetch.Core.Downloads;
using HyperFetch.Core.AI;
using HyperFetch.Core.Media;
using HyperFetch.Core.Sharing;
using HyperFetch.Core.Torrents;
using HyperFetch.Core.Catalog;
using HyperFetch.Catalog;
using HyperFetch.Downloads;
using HyperFetch.Infrastructure;
using HyperFetch.Media;
using HyperFetch.Torrents;
using HyperFetch.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HyperFetch.UI;

public partial class App : Application
{
    private IHost? _host;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        string? browserTargetUrl = null;
        var handoffArgument = e.Args.FirstOrDefault(argument =>
            argument.StartsWith("xsave:", StringComparison.OrdinalIgnoreCase));
        if (handoffArgument is not null &&
            !BrowserHandoffUri.TryParse(handoffArgument, out browserTargetUrl))
        {
            MessageBox.Show(
                "Le lien reçu depuis l’extension X-Save est invalide ou non sécurisé.",
                "X-Save — lien invalide",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            Shutdown(-1);
            return;
        }

        if (browserTargetUrl is not null &&
            MessageBox.Show(
                $"L’extension X-Save demande d’ouvrir ce lien :\n\n{browserTargetUrl}\n\nContinuer ?",
                "X-Save — confirmer le lien",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            Shutdown();
            return;
        }

        UserSettings settings;
        try
        {
            settings = UserSettings.Load();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           JsonException or ArgumentException)
        {
            MessageBox.Show(
                $"Les paramètres X-Save sont invalides : {exception.Message}",
                "X-Save — erreur de configuration",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
            return;
        }

        _host = Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                services.AddSingleton(settings);
                services.AddSingleton(settings.CreateDownloadOptions());
                services.AddSingleton<ILocalAiService>(serviceProvider =>
                    new OllamaLocalAiService(
                        serviceProvider.GetRequiredService<HttpClient>(),
                        Uri.TryCreate(settings.OllamaBaseUrl, UriKind.Absolute, out var uri)
                            ? uri
                            : new Uri("http://127.0.0.1:11434"),
                        settings.OllamaModel));
                services.AddSingleton<IDownloadHistoryStore>(_ => new SqliteDownloadHistoryStore(
                    Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "HyperFetch",
                        "history.sqlite")));
                services.AddSingleton(new SocketsHttpHandler
                {
                    ConnectTimeout = TimeSpan.FromSeconds(15),
                    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                    MaxConnectionsPerServer = 64,
                    AutomaticDecompression = DecompressionMethods.None
                });
                services.AddSingleton(serviceProvider => new HttpClient(
                    serviceProvider.GetRequiredService<SocketsHttpHandler>(),
                    disposeHandler: false)
                {
                    Timeout = TimeSpan.FromMinutes(2)
                });
                services.AddSingleton<IDownloadService, HttpDownloadService>();
                services.AddSingleton<ILocalFileSharingService>(serviceProvider =>
                    new LocalFileSharingService(
                        serviceProvider.GetRequiredService<ILogger<LocalFileSharingService>>()));
                services.AddSingleton<ICatalogSource, RssAtomCatalogSource>();
                services.AddSingleton<ICatalogSource, HtmlCatalogSource>();
                services.AddSingleton<ITorrentService>(serviceProvider =>
                    new MonoTorrentService(
                        networkOptions: serviceProvider
                            .GetRequiredService<UserSettings>()
                            .CreateTorrentNetworkOptions()));
                services.AddSingleton<IMediaCatalog, YoutubeMediaCatalog>();
                services.AddSingleton<IYoutubeVideoStreamProvider, YoutubeExplodeVideoStreamProvider>();
                services.AddSingleton<IYoutubeSelectedAudioStreamProvider, YoutubeExplodeAudioStreamProvider>();
                services.AddSingleton<IYoutubeAudioStreamProvider>(provider =>
                    provider.GetRequiredService<IYoutubeSelectedAudioStreamProvider>());
                services.AddSingleton<IFfmpegProcessRunner, ProcessFfmpegRunner>();
                services.AddSingleton<IPlaylistAudioDownloader, YoutubeExplodePlaylistAudioDownloader>();
                services.AddSingleton(serviceProvider => new PlaylistMp3Service(
                    serviceProvider.GetRequiredService<IMediaCatalog>(),
                    serviceProvider.GetRequiredService<IPlaylistAudioDownloader>(),
                    () => new FfmpegMp3Converter(
                        FfmpegLocator.FindExecutable(AppContext.BaseDirectory),
                        serviceProvider.GetRequiredService<IFfmpegProcessRunner>())));
                services.AddTransient<MediaDownloadViewModel>();
                services.AddTransient<LocalSharingViewModel>();
                services.AddTransient<MainViewModel>();
            })
            .Build();

        await _host.StartAsync();

        var window = new MainWindow
        {
            DataContext = _host.Services.GetRequiredService<MainViewModel>()
        };
        MainWindow = window;
        window.Show();
        var viewModel = (MainViewModel)window.DataContext;
        await viewModel.LocalSharing.StartAsync();
        await viewModel.RestoreResumableDownloadsAsync(
            settings.DownloadDirectory);
        await viewModel.RestoreTorrentsAsync();
        await viewModel.LoadHistoryAsync();
        if (browserTargetUrl is not null)
        {
            await viewModel.AddDownloadFromUrlAsync(browserTargetUrl);
        }
    }

    private void OnDispatcherUnhandledException(
        object sender,
        DispatcherUnhandledExceptionEventArgs e)
    {
        _host?.Services.GetService<ILogger<App>>()?.LogError(e.Exception, "Unhandled UI exception");
        MessageBox.Show(
            $"Une erreur inattendue s'est produite : {e.Exception.Message}",
            "X-Save — erreur",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            _host?.Services.GetService<ILogger<App>>()?.LogCritical(
                exception,
                "Unhandled exception; process termination requested: {IsTerminating}",
                e.IsTerminating);
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _host?.Services.GetService<ILogger<App>>()?.LogError(e.Exception, "Unobserved task exception");
        e.SetObserved();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            if (_host is IAsyncDisposable asyncHost)
            {
                await asyncHost.DisposeAsync();
            }
            else
            {
                _host.Dispose();
            }
        }

        base.OnExit(e);
    }
}

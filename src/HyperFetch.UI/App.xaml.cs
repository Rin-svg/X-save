using System.IO;
using System.Net.Http;
using System.Net;
using System.Windows;
using HyperFetch.Core.Downloads;
using HyperFetch.Core.Media;
using HyperFetch.Core.Torrents;
using HyperFetch.Downloads;
using HyperFetch.Media;
using HyperFetch.Torrents;
using HyperFetch.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace HyperFetch.UI;

public partial class App : Application
{
    private IHost? _host;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _host = Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                services.AddSingleton(new HttpDownloadOptions());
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
                services.AddSingleton<ITorrentService, MonoTorrentService>();
                services.AddSingleton<IMediaCatalog, YoutubeMediaCatalog>();
                services.AddSingleton<IYoutubeVideoStreamProvider, YoutubeExplodeVideoStreamProvider>();
                services.AddSingleton<IYoutubeSelectedAudioStreamProvider, YoutubeExplodeAudioStreamProvider>();
                services.AddSingleton<IYoutubeAudioStreamProvider>(provider =>
                    provider.GetRequiredService<IYoutubeSelectedAudioStreamProvider>());
                services.AddSingleton<IFfmpegProcessRunner, ProcessFfmpegRunner>();
                services.AddTransient<MediaDownloadViewModel>();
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
        await viewModel.RestoreResumableDownloadsAsync(
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads",
                "HyperFetch"));
        await viewModel.RestoreTorrentsAsync();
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

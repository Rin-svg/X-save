using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.ComponentModel;
using HyperFetch.UI.ViewModels;

namespace HyperFetch.UI;

public partial class MainWindow : Window
{
    private bool _shutdownStarted;
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
    }

    private void OnPreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = GetDroppedHttpUrl(e) is not null || GetDroppedTorrentFiles(e).Length > 0
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        var url = GetDroppedHttpUrl(e);
        if (url is not null)
        {
            if (DataContext is MainViewModel viewModel)
            {
                viewModel.AddDownloadFromUrl(url);
            }

            e.Handled = true;
            return;
        }

        var torrentFiles = GetDroppedTorrentFiles(e);
        if (torrentFiles.Length == 0 || DataContext is not MainViewModel torrentViewModel)
        {
            return;
        }

        foreach (var torrentFile in torrentFiles)
        {
            await torrentViewModel.ImportTorrentFileAsync(torrentFile);
        }

        e.Handled = true;
    }

    private static string? GetDroppedHttpUrl(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.UnicodeText) &&
            !e.Data.GetDataPresent(DataFormats.Text))
        {
            return null;
        }

        var text = e.Data.GetData(DataFormats.UnicodeText) as string
            ?? e.Data.GetData(DataFormats.Text) as string;
        if (!Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        return uri.AbsoluteUri;
    }

    private static string[] GetDroppedTorrentFiles(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
        {
            return [];
        }

        return paths
            .Where(path => string.Equals(
                Path.GetExtension(path),
                ".torrent",
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        ((Storyboard)FindResource("SignalOrbitMotion")).Begin(this, true);

        await Task.Delay(TimeSpan.FromMilliseconds(1850));
        if (!IsLoaded)
        {
            return;
        }

        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(450))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        fadeOut.Completed += (_, _) => LoadingOverlay.Visibility = Visibility.Collapsed;
        LoadingOverlay.BeginAnimation(OpacityProperty, fadeOut);
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        e.Cancel = true;
        if (_shutdownStarted)
        {
            return;
        }

        _shutdownStarted = true;
        try
        {
            await viewModel.StopAsync();
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                this,
                $"L’arrêt des téléchargements a rencontré une erreur : {exception.Message}",
                "X-Save — arrêt",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _allowClose = true;
            Close();
        }
    }
}

using System.Windows;
using System.Windows.Media.Animation;
using System.ComponentModel;
using HyperFetch.UI.ViewModels;

namespace HyperFetch.UI;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
            return;
        }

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
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        Closing -= OnClosing;
        e.Cancel = true;
        await viewModel.StopAsync();
        Close();
    }
}

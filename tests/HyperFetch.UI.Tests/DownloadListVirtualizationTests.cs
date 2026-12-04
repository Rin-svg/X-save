using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using HyperFetch.UI;

namespace HyperFetch.UI.Tests;

public sealed class DownloadListVirtualizationTests
{
    [Fact]
    public void MainWindow_RendersMediaTabAndVirtualizesDownloads()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow
                {
                    DataContext = new DownloadListContext(),
                    Width = 1200,
                    Height = 800,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 0,
                    Top = 0
                };
                app.MainWindow = window;
                window.Show();
                ProcessPendingDispatcherOperations(window.Dispatcher);
                window.UpdateLayout();

                var grid = Assert.IsType<DataGrid>(window.FindName("DownloadGrid"));
                grid.ApplyTemplate();
                grid.ScrollIntoView(grid.Items[0]);
                ProcessPendingDispatcherOperations(window.Dispatcher);
                grid.UpdateLayout();
                Assert.Equal(1_000, grid.Items.Count);
                Assert.True(VirtualizingPanel.GetIsVirtualizing(grid));
                Assert.Equal(VirtualizationMode.Recycling, VirtualizingPanel.GetVirtualizationMode(grid));
                Assert.True(ScrollViewer.GetCanContentScroll(grid));
                Assert.Contains(grid.Columns, column => Equals(column.Header, "PRIORITÉ"));
                var tabs = Assert.IsType<TabControl>(window.FindName("MainTabs"));
                Assert.Contains(tabs.Items.Cast<TabItem>(), tab => Equals(tab.Header, "Paramètres"));
                Assert.InRange(FindVisualChildren<DataGridRow>(grid).Count(), 1, 100);

                Assert.Contains(tabs.Items.Cast<TabItem>(), tab => Equals(tab.Header, "Médias"));

                tabs.SelectedIndex = 1;
                window.UpdateLayout();
                var renderedNames = FindVisualChildren<FrameworkElement>(window)
                    .Select(element => element.Name)
                    .ToHashSet(StringComparer.Ordinal);
                Assert.Contains("MediaUrlInput", renderedNames);
                Assert.Contains("LoadMediaButton", renderedNames);
                Assert.Contains("MediaPreviewImage", renderedNames);
                Assert.Contains("MediaDestinationInput", renderedNames);
                Assert.Contains("AudioChoicesPanel", renderedNames);
                Assert.Contains("VideoChoicesPanel", renderedNames);
                Assert.Contains("MediaDownloadButton", renderedNames);
                Assert.Contains("PlaylistVideosGrid", renderedNames);
                Assert.Contains("PlaylistDownloadProgressBar", renderedNames);

                var settingsTab = tabs.Items.Cast<TabItem>()
                    .Single(tab => Equals(tab.Header, "Paramètres"));
                tabs.SelectedItem = settingsTab;
                window.UpdateLayout();
                var settingsNames = FindVisualChildren<FrameworkElement>(window)
                    .Select(element => element.Name)
                    .ToHashSet(StringComparer.Ordinal);
                Assert.Contains("DownloadDirectoryInput", settingsNames);
                Assert.Contains("TorrentDestinationInput", settingsNames);
                Assert.Contains("SaveSettingsButton", settingsNames);

                window.Close();
                app.Shutdown();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "The WPF media screen test timed out.");
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }

    private static void ProcessPendingDispatcherOperations(Dispatcher dispatcher)
    {
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private sealed class DownloadListContext
    {
        public int SelectedTabIndex { get; set; }

        public ObservableCollection<DownloadItem> Downloads { get; } =
            new(Enumerable.Range(0, 1_000).Select(index => new DownloadItem(index)));
    }

    private sealed class DownloadItem(int index)
    {
        public string FileName => $"download-{index}.bin";
        public string Size => "1 Mo / 10 Mo";
        public string Speed => "1 Mo/s";
        public string Status => "Téléchargement";
        public string ConnectionMode => "8 connexions";
        public double ProgressPercent { get; set; } = index % 100;
    }
}

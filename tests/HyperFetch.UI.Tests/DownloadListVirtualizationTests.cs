using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using HyperFetch.UI;

namespace HyperFetch.UI.Tests;

public sealed class DownloadListVirtualizationTests
{
    [Fact]
    public void DownloadList_VirtualizesOneThousandItems()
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
                    DataContext = new DownloadListContext()
                };
                app.MainWindow = window;
                window.Show();
                window.UpdateLayout();

                var grid = Assert.IsType<DataGrid>(window.FindName("DownloadGrid"));
                grid.UpdateLayout();
                Assert.Equal(1_000, grid.Items.Count);
                Assert.True(VirtualizingPanel.GetIsVirtualizing(grid));
                Assert.Equal(VirtualizationMode.Recycling, VirtualizingPanel.GetVirtualizationMode(grid));
                Assert.True(ScrollViewer.GetCanContentScroll(grid));

                var realizedRows = FindVisualChildren<DataGridRow>(grid).Count();
                Assert.InRange(realizedRows, 1, 100);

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

        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "The WPF virtualization test timed out.");
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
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

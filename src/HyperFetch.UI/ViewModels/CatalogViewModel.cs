using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HyperFetch.Core.Catalog;
using Microsoft.Extensions.Logging;

namespace HyperFetch.UI.ViewModels;

public partial class CatalogViewModel : ObservableObject
{
    private const int PageSize = 20;
    private readonly ILogger<CatalogViewModel> _logger;
    private readonly Func<CatalogLink, CancellationToken, Task> _useLink;
    private IReadOnlyList<CatalogEntry> _allEntries = [];

    public CatalogViewModel(
        IEnumerable<ICatalogSource> catalogSources,
        ILogger<CatalogViewModel> logger,
        Func<CatalogLink, CancellationToken, Task> useLink)
    {
        Sources = catalogSources?.ToArray() ?? throw new ArgumentNullException(nameof(catalogSources));
        if (Sources.Count == 0)
        {
            throw new ArgumentException("Au moins une source de catalogue est requise.", nameof(catalogSources));
        }

        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _useLink = useLink ?? throw new ArgumentNullException(nameof(useLink));
        SelectedSource = Sources[0];
    }

    public ObservableCollection<CatalogEntry> Entries { get; } = [];

    public IReadOnlyList<ICatalogSource> Sources { get; }

    public int PageCount => Math.Max(1, (int)Math.Ceiling((double)FilteredEntries.Count / PageSize));

    public bool CanPreviousPage => CurrentPage > 1;

    public bool CanNextPage => CurrentPage < PageCount;

    [ObservableProperty]
    private string sourceUrl = string.Empty;

    [ObservableProperty]
    private string searchText = string.Empty;

    [ObservableProperty]
    private string status = "Saisissez l’URL d’un flux RSS, Atom ou d’une page HTML.";

    [ObservableProperty]
    private int currentPage = 1;

    [ObservableProperty]
    private ICatalogSource selectedSource = null!;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UseSelectedLinkCommand))]
    private CatalogEntry? selectedEntry;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UseSelectedLinkCommand))]
    private CatalogLink? selectedLink;

    private IReadOnlyList<CatalogEntry> FilteredEntries =>
        string.IsNullOrWhiteSpace(SearchText)
            ? _allEntries
            : _allEntries.Where(entry =>
                entry.Title.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ||
                entry.Description.Contains(SearchText, StringComparison.OrdinalIgnoreCase)).ToArray();

    partial void OnSearchTextChanged(string value)
    {
        CurrentPage = 1;
        SelectedEntry = null;
        RefreshPage();
    }

    partial void OnCurrentPageChanged(int value)
    {
        SelectedEntry = null;
        RefreshPage();
    }

    partial void OnSelectedEntryChanged(CatalogEntry? value)
    {
        SelectedLink = value?.Links.FirstOrDefault(link => link.Kind != CatalogLinkKind.WebPage);
    }

    [RelayCommand]
    private async Task LoadSourceAsync(CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(SourceUrl, UriKind.Absolute, out var sourceUri) ||
            (sourceUri.Scheme != Uri.UriSchemeHttp && sourceUri.Scheme != Uri.UriSchemeHttps))
        {
            Status = "Saisissez une URL HTTP ou HTTPS valide.";
            return;
        }

        Status = "Lecture du catalogue…";
        try
        {
            _allEntries = await SelectedSource.ReadAsync(sourceUri, cancellationToken).ConfigureAwait(true);
            CurrentPage = 1;
            SelectedEntry = null;
            RefreshPage();
            Status = $"{_allEntries.Count} entrée(s) chargée(s).";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Status = "Lecture du catalogue annulée.";
        }
        catch (Exception exception)
        {
            _allEntries = [];
            SelectedEntry = null;
            RefreshPage();
            Status = $"Source illisible : {exception.Message}";
            _logger.LogWarning(exception, "Could not read catalog source {SourceUri}", sourceUri);
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseSelectedLink))]
    private async Task UseSelectedLinkAsync(CancellationToken cancellationToken)
    {
        if (SelectedLink is not { } link)
        {
            return;
        }

        try
        {
            await _useLink(link, cancellationToken).ConfigureAwait(true);
            Status = link.Kind switch
            {
                CatalogLinkKind.Magnet => "Lien magnet envoyé au module BitTorrent.",
                CatalogLinkKind.TorrentFile => "Fichier torrent envoyé au module BitTorrent.",
                CatalogLinkKind.HttpDownload => "Téléchargement ajouté à la file HTTP.",
                _ => "Ce lien n’est pas un lien de téléchargement."
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Status = "Action sur le lien annulée.";
        }
        catch (Exception exception)
        {
            Status = $"Impossible d’utiliser ce lien : {exception.Message}";
            _logger.LogWarning(exception, "Could not use catalog link {CatalogUri}", link.Uri);
        }
    }

    private bool CanUseSelectedLink() =>
        SelectedLink is { Kind: not CatalogLinkKind.WebPage };

    [RelayCommand(CanExecute = nameof(CanGoToPreviousPage))]
    private void PreviousPage() => CurrentPage--;

    [RelayCommand(CanExecute = nameof(CanGoToNextPage))]
    private void NextPage() => CurrentPage++;

    private bool CanGoToPreviousPage() => CanPreviousPage;

    private bool CanGoToNextPage() => CanNextPage;

    private void RefreshPage()
    {
        var filteredEntries = FilteredEntries;
        var pageCount = Math.Max(1, (int)Math.Ceiling((double)filteredEntries.Count / PageSize));
        if (CurrentPage > pageCount)
        {
            CurrentPage = pageCount;
            return;
        }

        Entries.Clear();
        foreach (var entry in filteredEntries.Skip((CurrentPage - 1) * PageSize).Take(PageSize))
        {
            Entries.Add(entry);
        }

        OnPropertyChanged(nameof(PageCount));
        OnPropertyChanged(nameof(CanPreviousPage));
        OnPropertyChanged(nameof(CanNextPage));
        PreviousPageCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
    }
}

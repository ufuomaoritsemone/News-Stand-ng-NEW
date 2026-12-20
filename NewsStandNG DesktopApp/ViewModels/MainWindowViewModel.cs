using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Input;
using NigerianNewsGrid.Client.Models;
using NewsStandNG_DesktopApp.Commands;
using NewsStandNG_DesktopApp.Services;

namespace NewsStandNG_DesktopApp.ViewModels;

public sealed class MainWindowViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly NewsApiClient _newsApiClient = new();
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _activeRequest;
    private string _selectedCategory = "All";
    private string _searchText = string.Empty;
    private string _statusMessage = "Ready to load the latest stories.";
    private string _errorMessage = string.Empty;
    private bool _isBusy;
    private bool _hasArticles;
    private string _lastUpdatedText = "";
    private bool _disposed;

    public MainWindowViewModel()
    {
        Categories = new ObservableCollection<string>
        {
            "All",
            "Politics",
            "Business",
            "Technology",
            "Sports",
            "Entertainment",
            "Education",
            "Health"
        };
        RefreshCommand = new AsyncCommand(LoadArticlesAsync, () => !IsBusy);
        SearchCommand = new AsyncCommand(LoadArticlesAsync, () => !IsBusy);
        OpenArticleCommand = new RelayCommand<BriefingItem>(OpenArticle);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<string> Categories { get; }
    public ObservableCollection<BriefingItem> Articles { get; } = [];
    public AsyncCommand RefreshCommand { get; }
    public AsyncCommand SearchCommand { get; }
    public ICommand OpenArticleCommand { get; }

    public string SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (SetProperty(ref _selectedCategory, value))
            {
                _ = LoadArticlesAsync();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(EmptyStateMessage));
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(ShowEmptyState));
                RefreshCommand.NotifyCanExecuteChanged();
                SearchCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasArticles
    {
        get => _hasArticles;
        private set
        {
            if (SetProperty(ref _hasArticles, value))
            {
                OnPropertyChanged(nameof(ShowEmptyState));
            }
        }
    }

    public bool ShowEmptyState => !IsBusy && !HasArticles;

    public string EmptyStateMessage => string.IsNullOrWhiteSpace(ErrorMessage)
        ? "Try a different section or search term, or refresh to check for new stories."
        : "Check your internet connection and the configured API URL, then refresh to try again.";

    public string FooterMessage => $"API: {_newsApiClient.BaseUrl}  ·  {_lastUpdatedText}";

    public async Task LoadArticlesAsync()
    {
        if (_disposed)
        {
            return;
        }

        var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var previousRequest = _activeRequest;
        _activeRequest = request;
        previousRequest?.Cancel();

        IsBusy = true;
        ErrorMessage = string.Empty;
        StatusMessage = "Loading the latest stories…";

        try
        {
            var articles = await _newsApiClient.GetArticlesAsync(
                SelectedCategory,
                SearchText,
                request.Token);

            if (request.IsCancellationRequested)
            {
                return;
            }

            Articles.Clear();
            foreach (var article in articles)
            {
                Articles.Add(article);
            }

            HasArticles = Articles.Count > 0;
            StatusMessage = HasArticles
                ? $"Showing {Articles.Count} {SelectedCategory.ToLowerInvariant()} stories"
                : "No matching stories were returned.";
            _lastUpdatedText = $"Updated {DateTime.Now:t}";
            OnPropertyChanged(nameof(FooterMessage));
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException) when (!request.IsCancellationRequested)
        {
            if (ReferenceEquals(_activeRequest, request))
            {
                HasArticles = false;
                StatusMessage = "The news feed request timed out.";
                ErrorMessage = "The API did not respond in time. Check your connection and try again.";
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidOperationException)
        {
            if (ReferenceEquals(_activeRequest, request))
            {
                HasArticles = false;
                StatusMessage = "The news feed could not be loaded.";
                ErrorMessage = exception.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_activeRequest, request))
            {
                _activeRequest = null;
                IsBusy = false;
            }

            request.Dispose();
        }
    }

    private void OpenArticle(BriefingItem? article)
    {
        if (article is null ||
            !Uri.TryCreate(article.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            ErrorMessage = "This story does not have a valid web link.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            ErrorMessage = $"Could not open this story in your browser: {exception.Message}";
        }
        catch (InvalidOperationException exception)
        {
            ErrorMessage = $"Could not open this story in your browser: {exception.Message}";
        }
    }

    private bool SetProperty<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        _activeRequest?.Cancel();
        _newsApiClient.Dispose();
        _lifetime.Dispose();
    }
}

using NigerianNewGrid.ViewModels;

namespace NigerianNewGrid;

public partial class RecapPage : ContentPage
{
    private readonly RecapViewModel _viewModel;
    private bool _loaded;

    public RecapPage(RecapViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!_loaded)
        {
            _loaded = true;
            await _viewModel.LoadCommand.ExecuteAsync(null);
        }
    }
}

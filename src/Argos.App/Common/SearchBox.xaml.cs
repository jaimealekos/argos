using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Argos.App.Browser;

namespace Argos.App.Common;

/// <summary>
/// Caja de búsqueda unificada con desplegable de sugerencias (docs/DISENO.md §8.2.4). Su
/// <c>DataContext</c> es el <see cref="FilterBarViewModel"/> del navegador.
/// </summary>
public partial class SearchBox : UserControl
{
    /// <summary>Crea la caja de búsqueda.</summary>
    public SearchBox()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        SuggestionsList.SelectionChanged += OnSuggestionSelected;
    }

    private FilterBarViewModel? _viewModel;

    /// <summary>Lleva el foco al campo de texto.</summary>
    public void FocusInput() => SearchInput.Focus();

    /// <summary>Selecciona todo el texto del campo (Ctrl+F).</summary>
    public void SelectAll() => SearchInput.SelectAll();

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelChanged;

        _viewModel = DataContext as FilterBarViewModel;
        if (_viewModel is not null)
            _viewModel.PropertyChanged += OnViewModelChanged;
    }

    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FilterBarViewModel.Suggestions))
            UpdatePopup();
    }

    private void OnFocusChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Al enfocar la caja vacía se abre el desplegable con personas y lugares frecuentes
        // (docs/diseno-grafico/tarea-39-filtros.md §2.4): un clic para elegir, sin teclear.
        if (SearchInput.IsKeyboardFocusWithin && _viewModel is not null
            && string.IsNullOrEmpty(_viewModel.SearchText))
        {
            _viewModel.RefreshSuggestions();
        }

        UpdatePopup();
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.SearchText = string.Empty;
            _viewModel.RefreshSuggestions();
        }

        SearchInput.Focus();
    }

    private void OnSuggestionSelected(object sender, SelectionChangedEventArgs e)
    {
        if (SuggestionsList.SelectedItem is not SearchSuggestion suggestion || _viewModel is null)
            return;

        bool openPhotos = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        AcceptSuggestion(suggestion, openPhotos);
    }

    /// <summary>Intro acepta la sugerencia resaltada; Ctrl+Intro abre sus fotos (propuesta 23–25).</summary>
    private void OnSearchPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _viewModel is null)
            return;

        if (SuggestionsList.SelectedItem is not SearchSuggestion suggestion)
            return;

        bool openPhotos = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        AcceptSuggestion(suggestion, openPhotos);
        e.Handled = true;
    }

    private void AcceptSuggestion(SearchSuggestion suggestion, bool openPhotos)
    {
        _viewModel?.Accept(suggestion, openPhotos);
        SuggestionsList.SelectedItem = null;
        SuggestionsPopup.IsOpen = false;
    }

    private void UpdatePopup()
    {
        bool show = SearchInput.IsKeyboardFocusWithin && _viewModel is not null && _viewModel.Suggestions.Count > 0;
        SuggestionsPopup.IsOpen = show;
    }
}

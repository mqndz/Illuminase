using System.Windows;
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Media;
using Illuminase.App.ViewModels;
using Illuminase.App.Views.Controls;
using Illuminase.Core.Colors;

namespace Illuminase.App.Views.Pages;

public partial class LightingPage : UserControl
{
    private SettingsViewModel? _viewModel;
    private bool _syncing;

    public LightingPage()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    /// <summary>The live preview surface, handed to the render controller by the host.</summary>
    public GlowPreview PreviewSurface => Preview;

    /// <summary>
    /// The colour wheels are wired in code rather than by binding.
    ///
    /// The wheel exposes a <see cref="Color"/> while the view model stores a hex string, and
    /// a converter between them would fight itself: the wheel writes on every mouse move,
    /// the text box writes on every keystroke, and each would echo back into the other. The
    /// <c>_syncing</c> guard makes the direction of travel explicit instead.
    /// </summary>
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            PrimaryWheel.SelectedColorChangedHandler -= OnPrimaryWheelChanged;
            SecondaryWheel.SelectedColorChangedHandler -= OnSecondaryWheelChanged;
        }

        _viewModel = e.NewValue as SettingsViewModel;
        if (_viewModel is null) return;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        PrimaryWheel.SelectedColorChangedHandler += OnPrimaryWheelChanged;
        SecondaryWheel.SelectedColorChangedHandler += OnSecondaryWheelChanged;

        PushToWheels();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_syncing) return;

        if (e.PropertyName is nameof(SettingsViewModel.PrimaryHex)
                           or nameof(SettingsViewModel.SecondaryHex))
            PushToWheels();
    }

    private void PushToWheels()
    {
        if (_viewModel is null) return;

        _syncing = true;
        try
        {
            if (RgbColor.TryParseHex(_viewModel.PrimaryHex, out var p))
                PrimaryWheel.SelectedColor = Color.FromRgb(p.R8, p.G8, p.B8);

            if (RgbColor.TryParseHex(_viewModel.SecondaryHex, out var s))
                SecondaryWheel.SelectedColor = Color.FromRgb(s.R8, s.G8, s.B8);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnPrimaryWheelChanged(Color c)
    {
        if (_syncing || _viewModel is null) return;

        _syncing = true;
        try { _viewModel.SetPrimaryColor(RgbColor.FromBytes(c.R, c.G, c.B)); }
        finally { _syncing = false; }
    }

    private void OnSecondaryWheelChanged(Color c)
    {
        if (_syncing || _viewModel is null) return;

        _syncing = true;
        try { _viewModel.SetSecondaryColor(RgbColor.FromBytes(c.R, c.G, c.B)); }
        finally { _syncing = false; }
    }
}

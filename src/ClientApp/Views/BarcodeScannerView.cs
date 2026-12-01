using BarcodeScanning;

namespace eShop.ClientApp.Views;

public sealed class BarcodeScannerView : ContentView
{
    private readonly CameraView _camera = new() { CameraEnabled = false };
    private bool _isOpen;
    private bool _isActive = true;
    private bool _pickingImage;
    private bool _useCamera;
    private int _session;
    private Window _window;

    public event Action<string> BarcodeDetected;
    public event Action<Exception> CameraError;
    public event Action ImageBarcodeNotFound;
    public bool LastDetectionFromImage { get; private set; }

    public BarcodeScannerView()
    {
        BackgroundColor = Colors.Black;
        _camera.OnDetectionFinished += OnDetectionFinished;
        _camera.Loaded += OnCameraLoaded;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        var closeButton = new Button { Text = "取消", Margin = 16 };
        closeButton.Clicked += (_, _) => Close();

        var galleryButton = new Button { Text = "从相册选择", Margin = 16 };
        galleryButton.Clicked += OnGalleryClicked;

        var actions = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection(
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star))
        };
        actions.Add(galleryButton, 0, 0);
        actions.Add(closeButton, 1, 0);

        var layout = new Grid
        {
            BackgroundColor = Colors.Black,
            RowDefinitions = new RowDefinitionCollection(
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto))
        };
        layout.Add(new Label
        {
            Text = "将条形码或二维码对准相机，识别后自动返回",
            TextColor = Colors.White,
            HorizontalTextAlignment = TextAlignment.Center,
            Margin = 16
        }, 0, 0);
        layout.Add(_camera, 0, 1);
        layout.Add(actions, 0, 2);
        Content = layout;
    }

    public void Open(bool useCamera = true)
    {
        if (_isOpen)
        {
            return;
        }

        Interlocked.Increment(ref _session);
        LastDetectionFromImage = false;
        _useCamera = useCamera;
        _isOpen = true;
        IsVisible = true;
        StartCamera();
    }

    public void Close()
    {
        if (!_isOpen)
        {
            return;
        }

        _isOpen = false;
        Interlocked.Increment(ref _session);
        _camera.CameraEnabled = false;
        IsVisible = false;
    }

    private void StartCamera()
    {
        if (!_isOpen || !_useCamera || !_isActive || _pickingImage || !_camera.IsLoaded || _camera.CameraEnabled)
        {
            return;
        }

        try
        {
            _camera.CameraEnabled = true;
        }
        catch (Exception ex)
        {
            _useCamera = false;
            CameraError?.Invoke(ex);
        }
    }

    private void OnLoaded(object sender, EventArgs e)
    {
        _window = Window;
        if (_window is not null)
        {
            _window.Deactivated += OnWindowDeactivated;
            _window.Activated += OnWindowActivated;
        }
    }

    private void OnUnloaded(object sender, EventArgs e)
    {
        Close();
        if (_window is not null)
        {
            _window.Deactivated -= OnWindowDeactivated;
            _window.Activated -= OnWindowActivated;
            _window = null;
        }
    }

    private void OnCameraLoaded(object sender, EventArgs e) => StartCamera();

    private async void OnGalleryClicked(object sender, EventArgs e)
        => await PickImageAsync();

    public async Task PickImageAsync()
    {
        if (!_isOpen || _pickingImage)
        {
            return;
        }

        var session = _session;
        _pickingImage = true;
        _camera.CameraEnabled = false;
        try
        {
            var images = await MediaPicker.Default.PickPhotosAsync(new MediaPickerOptions
            {
                Title = "选择包含条形码或二维码的图片",
                SelectionLimit = 1
            });
            var image = images.FirstOrDefault();
            if (image is null || !_isOpen || session != _session)
            {
                return;
            }

            var results = await Methods.ScanFromImageAsync(image);
            if (!_isOpen || session != _session)
                return;
            var value = results.FirstOrDefault(result => !string.IsNullOrWhiteSpace(result.RawValue))?.RawValue;
            if (string.IsNullOrWhiteSpace(value))
            {
                ImageBarcodeNotFound?.Invoke();
                return;
            }

            Close();
            LastDetectionFromImage = true;
            BarcodeDetected?.Invoke(value);
        }
        catch (Exception ex)
        {
            CameraError?.Invoke(ex);
        }
        finally
        {
            _pickingImage = false;
            StartCamera();
        }
    }

    private void OnWindowDeactivated(object sender, EventArgs e)
    {
        _isActive = false;
        _camera.CameraEnabled = false;
    }

    private void OnWindowActivated(object sender, EventArgs e)
    {
        _isActive = true;
        StartCamera();
    }

    private void OnDetectionFinished(object sender, OnDetectionFinishedEventArg e)
    {
        var session = Volatile.Read(ref _session);
        var value = e.BarcodeResults.FirstOrDefault(result => !string.IsNullOrWhiteSpace(result.RawValue))?.RawValue;
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!_isOpen || !_useCamera || !_isActive || _pickingImage || session != _session)
            {
                return;
            }

            Close();
            LastDetectionFromImage = false;
            BarcodeDetected?.Invoke(value);
        });
    }
}

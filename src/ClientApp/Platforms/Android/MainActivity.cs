using Android.App;
using Android.Content;
using AndroidUri = Android.Net.Uri;
using Android.Content.PM;

namespace eShop.ClientApp;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode |
                           ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
[IntentFilter(new[] {Platform.Intent.ActionAppAction},
    Categories = new[] {global::Android.Content.Intent.CategoryDefault})]
public class MainActivity : MauiAppCompatActivity
{
    private const int SavePosCsvRequest = 28021;
    private TaskCompletionSource<AndroidUri?>? _posCsvDestination;

    internal async Task<bool> SavePosCsvAsync(string fileName, Stream content, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_posCsvDestination is not null)
            throw new InvalidOperationException("A POS CSV destination is already being selected.");

        var selection = new TaskCompletionSource<AndroidUri?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _posCsvDestination = selection;
        using var intent = new Intent(Intent.ActionCreateDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType("text/csv");
        intent.PutExtra(Intent.ExtraTitle, fileName);
        try
        {
            StartActivityForResult(intent, SavePosCsvRequest);
        }
        catch
        {
            _posCsvDestination = null;
            throw;
        }

        using var destination = await selection.Task.WaitAsync(ct);
        if (destination is null)
            return false;

        using var output = ContentResolver?.OpenOutputStream(destination, "wt")
            ?? throw new IOException("Unable to open the selected POS CSV destination.");
        await content.CopyToAsync(output, ct);
        await output.FlushAsync(ct);
        return true;
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != SavePosCsvRequest)
            return;

        var selection = _posCsvDestination;
        _posCsvDestination = null;
        selection?.TrySetResult(resultCode == Result.Ok ? data?.Data : null);
    }

    protected override void OnResume()
    {
        base.OnResume();

        Platform.OnResume(this);
    }

    protected override void OnNewIntent(Android.Content.Intent intent)
    {
        base.OnNewIntent(intent);

        Platform.OnNewIntent(intent);
    }
}

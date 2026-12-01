using Android.App;
using Android.Content;
using Android.Content.PM;
using AndroidUri = Android.Net.Uri;
using MauiPlatform = global::Microsoft.Maui.ApplicationModel.Platform;

namespace eShop.ClientApp;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode |
                           ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
[IntentFilter(new[] {MauiPlatform.Intent.ActionAppAction},
    Categories = new[] {global::Android.Content.Intent.CategoryDefault})]
public class MainActivity : MauiAppCompatActivity
{
    private const int SavePosCsvRequest = 28021;
    private TaskCompletionSource<AndroidUri?>? _posCsvDestination;
    private const int DiscoveryPhoneRequest = 28022;
    private TaskCompletionSource<AndroidUri?>? _discoveryPhone;

    internal async Task<(string Name,string Phone)?> PickDiscoveryPhoneAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(_discoveryPhone is not null)throw new InvalidOperationException("请先完成当前联系人选择。");
        var selection=new TaskCompletionSource<AndroidUri?>(TaskCreationOptions.RunContinuationsAsynchronously);_discoveryPhone=selection;
        using var intent=new Intent(Intent.ActionPick);intent.SetType("vnd.android.cursor.dir/phone_v2");
        try{
            StartActivityForResult(intent,DiscoveryPhoneRequest);
            using var uri=await selection.Task.WaitAsync(ct);
            if(uri is null)return null;
            if(uri.Scheme!="content")throw new InvalidOperationException("所选联系人数据无效。");
            // ACTION_PICK grants temporary access to this one selected phone row.
            // This path never requests READ_CONTACTS or queries the full address book.
            using var cursor=ContentResolver?.Query(uri,new[]{"display_name","data1"},null,null,null);
            if(cursor is null||!cursor.MoveToFirst())return null;
            return(cursor.GetString(0)??"本机联系人",cursor.GetString(1)??"");
        }finally{if(ReferenceEquals(_discoveryPhone,selection))_discoveryPhone=null;}
    }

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
        if(requestCode==DiscoveryPhoneRequest){var selected=_discoveryPhone;_discoveryPhone=null;selected?.TrySetResult(resultCode==Result.Ok?data?.Data:null);return;}
        if (requestCode != SavePosCsvRequest)
            return;

        var selection = _posCsvDestination;
        _posCsvDestination = null;
        selection?.TrySetResult(resultCode == Result.Ok ? data?.Data : null);
    }

    protected override void OnResume()
    {
        base.OnResume();

        MauiPlatform.OnResume(this);
    }

    protected override void OnNewIntent(Android.Content.Intent intent)
    {
        base.OnNewIntent(intent);

        MauiPlatform.OnNewIntent(intent);
    }
}

#:sdk Microsoft.NET.Sdk.Web
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

var root = Path.GetFullPath(args[0]);
var platform = args[1];
var port = int.Parse(args[2]);
var identity = args[3];
using var pem = platform == "android" ? X509Certificate2.CreateFromPemFile(args[4], args[5]) : null;
using var certificate = pem is null
    ? LoadWindowsCertificate(args[6])
    : X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pfx), null);
var builder = WebApplication.CreateBuilder(Array.Empty<string>());
builder.WebHost.ConfigureKestrel(server =>
    server.Listen(IPAddress.Loopback, port, listener => listener.UseHttps(certificate)));
var app = builder.Build();
app.MapGet("/health", () => Results.Text(identity));
var pattern = platform == "android"
    ? @"\Aclientapp-\d+\.\d+\.\d+(?:\.\d+)?\.apk\z"
    : @"\Aclientapp-win-\d+\.\d+\.\d+(?:\.\d+)?\.zip\z";
app.MapGet("/{name}", (string name, HttpContext context) =>
{
    var isManifest = name == $"version-{platform}.json";
    if (!isManifest && !Regex.IsMatch(name, pattern))
        return Results.NotFound();
    var path = Path.Combine(root, name);
    if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
        return Results.NotFound();

    context.Response.Headers.CacheControl = "no-store";
    var contentType = isManifest ? "application/json"
        : platform == "android" ? "application/vnd.android.package-archive" : "application/zip";
    return Results.File(path, contentType, enableRangeProcessing: true);
});

using var expiration = new CancellationTokenSource();
if (certificate.NotAfter - DateTime.Now < TimeSpan.FromDays(30))
    expiration.CancelAfter(TimeSpan.FromTicks(Math.Max(0, (certificate.NotAfter - DateTime.Now).Ticks)));
await app.RunAsync(expiration.Token);

static X509Certificate2 LoadWindowsCertificate(string thumbprint)
{
    using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
    store.Open(OpenFlags.ReadOnly);
    return store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false)[0];
}

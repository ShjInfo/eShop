namespace eShop.ClientApp.Services.Updates;

internal interface IUpdateInstaller
{
    string PackagePath { get; }
    void EnsureAvailable();
    Task InstallAsync(string package, UpdateRelease release);
}

internal class UpdateInstallException(string message) : Exception(message);

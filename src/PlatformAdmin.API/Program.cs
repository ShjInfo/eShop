using eShop.PlatformAdmin.API;
using eShop.ServiceDefaults;
using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.AspNetCore.Authentication.JwtBearer;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddDefaultAuthentication();
builder.Services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
    options.TokenValidationParameters.ValidateAudience = true);
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("PlatformAdmin", policy => policy.RequireAuthenticatedUser().RequireClaim("scope", "platform-admin"));
builder.Services.AddProblemDetails();
builder.Services.AddSingleton<PlatformAdminRepository>();
builder.Services.AddSingleton<ShopProvisioningService>();

var app = builder.Build();
app.MapDefaultEndpoints();
app.UseExceptionHandler();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/api/platform/shops", async (HttpContext context, PlatformAdminRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsPlatformAdminAsync(context, repository, cancellationToken))
        return context.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();
    return Results.Ok(await repository.GetShopsAsync(cancellationToken));
})
    .RequireAuthorization("PlatformAdmin");

app.MapGet("/api/platform/customers", async (HttpContext context, PlatformAdminRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsPlatformAdminAsync(context, repository, cancellationToken))
        return context.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();
    return Results.Ok(await repository.GetCustomersAsync(cancellationToken));
}).RequireAuthorization("PlatformAdmin");

app.MapPut("/api/platform/customers/{personGuid:guid}/status", async (Guid personGuid, CustomerStatusRequest request, HttpContext context, PlatformAdminRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsPlatformAdminAsync(context, repository, cancellationToken))
        return context.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();
    return await repository.SetCustomerStatusAsync(personGuid, request.Active, cancellationToken) ? Results.Ok() : Results.NotFound();
}).RequireAuthorization("PlatformAdmin");

app.MapDelete("/api/platform/customers/{personGuid:guid}", async (Guid personGuid, HttpContext context, PlatformAdminRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsPlatformAdminAsync(context, repository, cancellationToken))
        return context.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();
    var actor = context.User.FindFirst("global_person_id")?.Value;
    if (!Guid.TryParse(actor, out var actorPersonGuid)) return Results.Forbid();
    var result = await repository.DeleteCustomerAsync(personGuid, actorPersonGuid, cancellationToken);
    return result.Deleted ? Results.Ok(result) : result.HasEntities ? Results.Conflict(result) : Results.NotFound();
}).RequireAuthorization("PlatformAdmin");

app.MapPost("/api/platform/shops", async (RegisterShopRequest request, HttpContext context,
    PlatformAdminRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsPlatformAdminAsync(context, repository, cancellationToken))
        return context.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();

    try
    {
        var shop = await repository.RegisterShopAsync(request, cancellationToken);
        return Results.Created($"/api/platform/shops/{shop.Id}", shop);
    }
    catch (ShopRegistrationException exception)
    {
        return Results.Problem(exception.Message, statusCode: exception.StatusCode);
    }
})
    .RequireAuthorization("PlatformAdmin");

app.MapGet("/api/platform/shops/{id:int}", async (int id, HttpContext context,
    PlatformAdminRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsPlatformAdminAsync(context, repository, cancellationToken))
        return context.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();
    var shop = await repository.GetShopAsync(id, cancellationToken);
    return shop is null ? Results.NotFound() : Results.Ok(shop);
})
    .RequireAuthorization("PlatformAdmin");

app.MapPost("/api/platform/shops/{id:int}/provision", async (int id, HttpContext context,
    PlatformAdminRepository repository, ShopProvisioningService provisioning, CancellationToken cancellationToken) =>
{
    if (!await IsPlatformAdminAsync(context, repository, cancellationToken))
        return context.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();
    try
    {
        return Results.Accepted($"/api/platform/shops/{id}", await provisioning.StartAsync(id, cancellationToken));
    }
    catch (ShopRegistrationException exception)
    {
        return Results.Problem(exception.Message, statusCode: exception.StatusCode);
    }
})
    .RequireAuthorization("PlatformAdmin");

app.MapGet("/api/platform/templates/products", async (HttpContext context, PlatformAdminRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsPlatformAdminAsync(context, repository, cancellationToken))
        return context.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();
    return Results.Ok(await repository.GetProductTemplatesAsync(cancellationToken));
})
    .RequireAuthorization("PlatformAdmin");

app.Run();

static async Task<bool> IsPlatformAdminAsync(HttpContext context, PlatformAdminRepository repository, CancellationToken cancellationToken)
{
    var claim = context.User.FindFirst("global_person_id")?.Value;
    return Guid.TryParse(claim, out var globalPersonId)
        && await repository.IsPlatformAdminAsync(globalPersonId, cancellationToken);
}

public sealed class ShopProvisioningService(
    IConfiguration configuration,
    PlatformAdminRepository repository,
    ILogger<ShopProvisioningService> logger,
    IHostEnvironment environment)
{
    private readonly ConcurrentDictionary<int, Task> _running = new();

    public async Task<ShopProvisioningStart> StartAsync(int shopId, CancellationToken cancellationToken)
    {
        var shop = await repository.GetShopAsync(shopId, cancellationToken)
            ?? throw new ShopRegistrationException("店铺不存在。", 404);
        if (shop.DatabaseProvisioningStatus == 2)
            return new ShopProvisioningStart(shop.Id, shop.DatabaseProvisioningStatus, false, "分店数据库已经完成初始化。");
        if (_running.ContainsKey(shopId))
            return new ShopProvisioningStart(shop.Id, shop.DatabaseProvisioningStatus, false, "分店数据库正在初始化。");

        var scriptPath = ResolveScriptPath(configuration["ShopProvisioning:ScriptPath"]);
        if (!File.Exists(scriptPath))
            throw new ShopRegistrationException($"找不到分店数据库初始化脚本：{scriptPath}", 503);
        var platformBaseUrl = configuration["ShopProvisioning:PlatformBaseUrl"];
        if (!Uri.TryCreate(platformBaseUrl, UriKind.Absolute, out var platformUri)
            || platformUri.Scheme is not ("http" or "https"))
            throw new ShopRegistrationException("请在服务端配置有效的 ShopProvisioning:PlatformBaseUrl。", 503);

        if (!_running.TryAdd(shopId, Task.CompletedTask))
            return new ShopProvisioningStart(shop.Id, shop.DatabaseProvisioningStatus, false, "分店数据库正在初始化。");

        var task = RunAsync(shop, scriptPath, platformBaseUrl);
        _ = task.ContinueWith(completedTask =>
        {
            _running.TryRemove(shopId, out var ignoredTask);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return new ShopProvisioningStart(shop.Id, shop.DatabaseProvisioningStatus, true, "已启动分店数据库初始化。");
    }

    private async Task RunAsync(PlatformShopSummary shop, string scriptPath, string platformBaseUrl)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = configuration["ShopProvisioning:PowerShellCommand"] ?? "pwsh",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);
        startInfo.ArgumentList.Add("-Server");
        startInfo.ArgumentList.Add(configuration["ShopProvisioning:Server"] ?? "localhost");
        startInfo.ArgumentList.Add("-PlatformDatabaseName");
        startInfo.ArgumentList.Add(configuration["ShopProvisioning:PlatformDatabaseName"] ?? "wjzc");
        startInfo.ArgumentList.Add("-GlobalShopId");
        startInfo.ArgumentList.Add(shop.Id.ToString());
        startInfo.ArgumentList.Add("-DatabasePrefix");
        startInfo.ArgumentList.Add(configuration["ShopProvisioning:DatabasePrefix"] ?? "wjzc_shop");
        startInfo.ArgumentList.Add("-PlatformBaseUrl");
        startInfo.ArgumentList.Add(platformBaseUrl);
        var objectStorageRoot = configuration["ShopProvisioning:ObjectStorageRoot"];
        if (!string.IsNullOrWhiteSpace(objectStorageRoot))
        {
            startInfo.ArgumentList.Add("-ObjectStorageRoot");
            startInfo.ArgumentList.Add(objectStorageRoot);
        }
        if (shop.DatabaseProvisioningStatus is 1 or 3)
            startInfo.ArgumentList.Add("-Resume");
        startInfo.ArgumentList.Add("-Confirm:$false");

        try
        {
            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动 PowerShell 初始化进程。");
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var output = await outputTask;
            var error = await errorTask;
            if (process.ExitCode != 0)
            {
                logger.LogError("Shop {ShopId} provisioning failed with exit code {ExitCode}: {Error}. Output: {Output}", shop.Id, process.ExitCode, error, output);
                await repository.MarkProvisioningFailedAsync(shop.Id, CancellationToken.None);
            }
            else
                logger.LogInformation("Shop {ShopId} provisioning completed: {Output}", shop.Id, output);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Shop {ShopId} provisioning process failed to start or complete.", shop.Id);
            await repository.MarkProvisioningFailedAsync(shop.Id, CancellationToken.None);
        }
    }

    private string ResolveScriptPath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var configuredCandidate = Path.IsPathRooted(configuredPath)
                ? Path.GetFullPath(configuredPath)
                : Path.GetFullPath(Path.Combine(environment.ContentRootPath, configuredPath));
            if (File.Exists(configuredCandidate))
                return configuredCandidate;
        }

        var publishedCandidate = Path.Combine(AppContext.BaseDirectory, "database", "Provision-ShopDatabase.ps1");
        if (File.Exists(publishedCandidate))
            return publishedCandidate;

        return Path.GetFullPath(Path.Combine(environment.ContentRootPath, "../../docs/database/Provision-ShopDatabase.ps1"));
    }
}

public sealed record ShopProvisioningStart(int ShopId, byte Status, bool Started, string Message);

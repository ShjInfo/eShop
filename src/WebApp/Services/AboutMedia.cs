namespace eShop.WebApp.Services;

internal static class AboutMedia
{
    internal const string Product = "product-demo";
    internal const string Training = "finance-training";

    internal static string? Find(IConfiguration configuration, string name)
    {
        var root = configuration["About:MediaDirectory"];
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
            return null;

        var path = Path.Combine(root, name + ".mp4");
        return File.Exists(path) ? path : null;
    }

    internal static void MapAboutMedia(this WebApplication app)
    {
        var media = app.MapGroup("/about/media").AllowAnonymous();
        media.MapGet("/{name}.mp4", IResult (string name, IConfiguration configuration) =>
            name is Product or Training && Find(configuration, name) is { } path
                ? Results.File(path, "video/mp4", enableRangeProcessing: true)
                : Results.NotFound());
    }
}

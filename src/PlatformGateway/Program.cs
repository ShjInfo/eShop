using eShop.PlatformGateway;
using eShop.ServiceDefaults;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot")
});
builder.Services.AddPlatformGateway(builder.Configuration);
builder.AddBasicServiceDefaults();
var app = builder.Build();
app.UsePlatformGateway();
app.Run();

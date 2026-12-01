using System.Reflection;

namespace eShop.ClientApp.WinUI;

// Win2D family-name discovery can fail in an unpackaged Windows app. Supply
// the names from these bundled fonts' name tables instead of filename guesses.
internal sealed class WindowsIconFontRegistrar(IFontRegistrar inner) : IFontRegistrar
{
    public void Register(string filename, string alias, Assembly assembly) => inner.Register(filename, alias, assembly);
    public void Register(string filename, string alias) => inner.Register(filename, alias);

    public string GetFont(string font) => font switch
    {
        "FontAwesome-Solid" or "FontAwesomeSolid.otf" => "ms-appx:///FontAwesomeSolid.otf#Font Awesome 5 Free Solid",
        "FontAwesome-Regular" or "FontAwesomeRegular.otf" => "ms-appx:///FontAwesomeRegular.otf#Font Awesome 5 Free Regular",
        _ => inner.GetFont(font)
    };
}

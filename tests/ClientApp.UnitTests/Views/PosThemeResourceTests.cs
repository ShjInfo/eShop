using System.Xml.Linq;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics.Converters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ClientApp.UnitTests.Views;

/// <summary>
/// WK-20261207-24：POS 分部改用 SetDynamicResource 后，编译期不校验资源类型与键名。
/// 这里在 MAUI 测试宿主里按生产调用顺序（先 SetDynamicResource、后挂到页面）验证三件事：
/// 键确实在 Colors.xaml、Color 资源能落到 Color 属性、Color 资源能落到 Border.Stroke（Brush 属性）。
/// </summary>
[TestClass, DoNotParallelize]
public sealed class PosThemeResourceTests
{
    private static readonly XNamespace Maui = "http://schemas.microsoft.com/dotnet/2021/maui";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2009/xaml";

    [TestMethod]
    public void EveryDynamicResourceKeyUsedByPosExistsInColorsXaml()
    {
        var page = new ContentPage { Resources = ThemeColors() };
        var missing = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(SourceRoot(), "src", "ClientApp", "Views"), "ShopPosView*.cs"))
        {
            foreach (var match in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(file), "SetDynamicResource\\((?:[^,]+),\\s*\"([A-Za-z0-9]+)\"\\)").Cast<System.Text.RegularExpressions.Match>())
            {
                var key = match.Groups[1].Value;
                if (!page.Resources.ContainsKey(key)) missing.Add($"{Path.GetFileName(file)}:{key}");
            }
        }
        CollectionAssert.AreEqual(Array.Empty<string>(), missing, "POS 引用了 Colors.xaml 没有的资源键：" + string.Join("、", missing));
    }

    [TestMethod]
    public void BorderStrokeAcceptsColorResourceAndBecomesBrush()
    {
        var page = new ContentPage { Resources = ThemeColors() };
        var panel = new Border();
        panel.SetDynamicResource(Border.StrokeProperty, "LineColor");
        page.Content = panel;

        Assert.IsInstanceOfType(panel.Stroke, typeof(SolidColorBrush),
            "Border.Stroke 为 Brush 属性，Color 资源未转换成 Brush，POS 面板描边会失效。");
        Assert.AreEqual(Color.FromArgb("#E3DCCE"), ((SolidColorBrush)panel.Stroke!).Color);
    }

    [TestMethod]
    public void ButtonColorsResolveFromColorResources()
    {
        var page = new ContentPage { Resources = ThemeColors() };
        var tab = new Button();
        tab.SetDynamicResource(Button.BackgroundColorProperty, "PrimaryColor");
        tab.SetDynamicResource(Button.TextColorProperty, "OnPrimaryColor");
        page.Content = tab;

        Assert.AreEqual(Color.FromArgb("#14532D"), tab.BackgroundColor);
        Assert.AreEqual(Color.FromArgb("#FFFFFF"), tab.TextColor);
    }

    [TestMethod]
    public void FontImageSourceColorResolvesWhenAttachedAsButtonImage()
    {
        var page = new ContentPage { Resources = ThemeColors() };
        var glyph = new FontImageSource { FontFamily = "FontAwesome-Solid", Glyph = "\uf066", Size = 18 };
        glyph.SetDynamicResource(FontImageSource.ColorProperty, "Muted2Color");
        var button = new Button { ImageSource = glyph };
        page.Content = button;

        Assert.AreEqual(Color.FromArgb("#5B6B60"), glyph.Color,
            "FontImageSource 作为 Button.ImageSource 时动态资源未解析，POS 全视图图标会丢失主题色。");
    }

    private static ResourceDictionary ThemeColors()
    {
        var path = Path.Combine(SourceRoot(), "src", "ClientApp", "Resources", "Styles", "Colors.xaml");
        var converter = new ColorTypeConverter();
        var dictionary = new ResourceDictionary();
        foreach (var color in XDocument.Load(path).Descendants(Maui + "Color"))
        {
            var key = (string?)color.Attribute(Xaml + "Key");
            if (key is null) continue;
            dictionary[key] = (Color)converter.ConvertFromInvariantString(color.Value.Trim())!;
        }
        return dictionary;
    }

    private static string SourceRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "src", "ClientApp", "App.xaml")))
            folder = folder.Parent;
        Assert.IsNotNull(folder, "Cannot locate the source checkout.");
        return folder!.FullName;
    }
}

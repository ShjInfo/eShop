using System.Reflection;
using System.Xml.Linq;
using Microsoft.Maui.Controls;

namespace ClientApp.UnitTests.Views;

[TestClass]
public sealed class AdminNavigationStyleTests
{
    [TestMethod]
    [DataRow("AdminNavigationHost.xaml")]
    [DataRow("PlatformShopCategoryView.xaml")]
    public void NavigationPagePropertiesAreSupportedByTheirControls(string fileName)
    {
        var folder=new DirectoryInfo(AppContext.BaseDirectory);
        while(folder is not null&&!File.Exists(Path.Combine(folder.FullName,"src","ClientApp","Views","AdminNavigationHost.xaml")))folder=folder.Parent;
        Assert.IsNotNull(folder,"Cannot locate the source checkout.");
        var document=XDocument.Load(Path.Combine(folder.FullName,"src","ClientApp","Views",fileName));
        XNamespace maui="http://schemas.microsoft.com/dotnet/2021/maui";
        foreach(var owner in document.Descendants().Where(x=>x.Name==maui+"Style"||x.Name==maui+"DataTrigger"))
        {
            var typeName=(string?)owner.Attribute("TargetType");if(typeName is null)continue;
            var type=typeof(Button).Assembly.GetType("Microsoft.Maui.Controls."+typeName);
            Assert.IsNotNull(type,$"Unknown target type {typeName}");
            foreach(var setter in owner.Elements(maui+"Setter"))
            {
                var property=(string?)setter.Attribute("Property");Assert.IsNotNull(property);
                var field=type.GetField(property+"Property",BindingFlags.Public|BindingFlags.Static|BindingFlags.FlattenHierarchy);
                Assert.IsNotNull(field,$"{typeName}.{property} is not a supported bindable property.");
            }
        }
        foreach(var button in document.Descendants(maui+"Button"))
        foreach(var attribute in button.Attributes().Where(x=>x.Name.Namespace==XNamespace.None&&!x.Name.LocalName.Contains('.')))
        {
            var property=attribute.Name.LocalName;
            Assert.IsTrue(typeof(Button).GetProperty(property) is not null||typeof(Button).GetEvent(property) is not null,
                $"{fileName}: Button.{property} is not a supported property or event.");
        }
    }
}

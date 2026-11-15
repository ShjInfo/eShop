using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class PasswordResetViewResourceTests
{
    [TestMethod]
    [DataRow("LoginView.xaml")]
    [DataRow("PlatformCustomerListView.xaml")]
    [DataRow("RegistrationView.xaml")]
    [DataRow("ProfileView.xaml")]
    public void PasswordResetViewsResolveStaticResourcesInTheirActualScope(string view)
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"eShop.slnx")))root=root.Parent;
        Assert.IsNotNull(root);
        var client=Path.Combine(root.FullName,"src","ClientApp");
        var viewPath=Path.Combine(client,"Views",view);
        var documents=Directory.EnumerateFiles(Path.Combine(client,"Resources"),"*.xaml",SearchOption.AllDirectories)
            .Append(Path.Combine(client,"App.xaml")).Append(viewPath).Select(XDocument.Load).ToArray();
        XNamespace x="http://schemas.microsoft.com/winfx/2009/xaml";
        var keys=documents.SelectMany(d=>d.Descendants()).Select(e=>e.Attribute(x+"Key")?.Value).Where(k=>k is not null).ToHashSet();
        var referenced=XDocument.Load(viewPath).Descendants().Attributes().SelectMany(a=>Regex.Matches(a.Value,@"\{StaticResource\s+([^}]+)\}").Cast<Match>())
            .Select(m=>m.Groups[1].Value.Trim()).Distinct();
        foreach(var key in referenced)Assert.IsTrue(keys.Contains(key),$"{view}: resource '{key}' is not available to this page.");
    }
}

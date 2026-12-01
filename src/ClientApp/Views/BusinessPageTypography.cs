namespace eShop.ClientApp.Views;

// Business-form defaults in docs/clientapp-business-form-guidelines.md. Keep OS font scaling enabled.
internal static class BusinessPageTypography
{
    internal const double TitleSize=16;
    internal const double SectionSize=14;
    internal const double BodySize=14;
    internal const double TableSize=13;
    internal const double CaptionSize=12;
    internal const double FootnoteSize=11;

    internal static Label Title(string text,string id=null)=>Create(text,id,TitleSize,false,SemanticHeadingLevel.Level1);
    internal static Label Section(string text,string id=null)=>Create(text,id,SectionSize,true,SemanticHeadingLevel.Level2);
    internal static Label Body(string text,string id=null)=>Create(text,id,BodySize,false);
    internal static void ApplyPageTitle(ContentPage page)
    {
        NavigationPage.SetTitleView(page,Title(page.Title));
        Shell.SetTitleView(page,Title(page.Title));
    }

    private static Label Create(string text,string id,double size,bool bold,SemanticHeadingLevel heading=SemanticHeadingLevel.None)
    {
        var label=new Label {Text=text,AutomationId=id,FontSize=size,FontAttributes=bold?FontAttributes.Bold:FontAttributes.None,
            FontAutoScalingEnabled=true,LineBreakMode=LineBreakMode.WordWrap};
        if(heading!=SemanticHeadingLevel.None)SemanticProperties.SetHeadingLevel(label,heading);
        return label;
    }
}

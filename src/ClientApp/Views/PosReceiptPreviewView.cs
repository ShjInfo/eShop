using eShop.ClientApp.Services.Pos;

namespace eShop.ClientApp.Views;

public sealed class PosReceiptPreviewView:ContentView
{
    public event EventHandler Closed;
    private readonly ContentView _paper=new();
    private readonly Picker _width=new(){ItemsSource=new[]{"80 mm","58 mm"},FontSize=14,AutomationId="PosReceiptPreviewWidth"};
    private readonly PosReceipt _receipt;
    private readonly string _encoding;

    public PosReceiptPreviewView(PosReceipt receipt,int paperWidth,string encoding)
    {
        _receipt=receipt;_encoding=encoding;
        this.SetAppThemeColor(BackgroundColorProperty,Color.FromArgb("#F4F6F4"),Color.FromArgb("#111827"));
        var close=new Button{Text="关闭",FontSize=13,AutomationId="PosReceiptPreviewClose"};
        close.Clicked+=(_,_)=>Closed?.Invoke(this,EventArgs.Empty);
        var heading=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};
        heading.Add(BusinessPageTypography.Title("小票版式预览"));heading.Add(close,1);
        _width.SelectedIndex=paperWidth==58?1:0;_width.SelectedIndexChanged+=(_,_)=>ShowPaper();
        Content=new Grid{Padding=16,RowSpacing=10,RowDefinitions=[new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Star)]};
        var root=(Grid)Content;root.Add(heading);root.Add(_width,0,1);
        root.Add(new Label{FontSize=BusinessPageTypography.CaptionSize,Text=receipt.Kind==PosReceiptKind.LayoutSample?"非交易样张；金额仅作排版示例，预览不会打印或收款。实际字体以打印机为准。":"按所选纸宽预览已入账小票；预览不会打印。实际字体以打印机为准。"},0,2);
        root.Add(new ScrollView{Content=_paper},0,3);ShowPaper();
    }

    private void ShowPaper()
    {
        var width=_width.SelectedIndex==1?58:80;
        var layout=PosReceiptPrintLayout.Create(_receipt,new("Fake","",width,"Fake",_encoding));
        _paper.Content=CreatePaper(layout);
    }

    internal static View CreatePaper(PosReceiptPrintLayout layout)
    {
        var width=layout.PaperWidth;
        var lines=new VerticalStackLayout{Spacing=2,Padding=12,MaximumWidthRequest=width==58?280:400,HorizontalOptions=LayoutOptions.Center};
        foreach(var element in layout.Elements)
        {
            if(element.Kind==PosReceiptElementKind.Qr)
            {
                var bytes=QRCoder.PngByteQRCodeHelper.GetQRCode(element.Text,QRCoder.QRCodeGenerator.ECCLevel.M,6);
                lines.Add(new Image{WidthRequest=140,HeightRequest=140,HorizontalOptions=LayoutOptions.Center,Source=ImageSource.FromStream(()=>new MemoryStream(bytes))});
            }
            else
            {
                Label Line(string text,TextAlignment alignment)=>new(){Text=text,FontFamily=OperatingSystem.IsWindows()?"Consolas":"monospace",FontSize=element.DoubleWidth?20:element.DoubleHeight?14:width==58?12:11,
                    FontAttributes=element.Bold?FontAttributes.Bold:FontAttributes.None,TextColor=Colors.Black,HorizontalTextAlignment=alignment,LineHeight=1.15};
                if(element.RightText is not null)
                {
                    var pair=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=8};
                    pair.Add(Line(element.LeftText,TextAlignment.Start));pair.Add(Line(element.RightText,TextAlignment.End),1);lines.Add(pair);
                }
                else lines.Add(Line(element.Text,element.Alignment switch {PosReceiptAlignment.Center=>TextAlignment.Center,PosReceiptAlignment.Right=>TextAlignment.End,_=>TextAlignment.Start}));
            }
        }
        return new Border{Content=lines,BackgroundColor=Colors.White,Stroke=Color.FromArgb("#D6DDD9"),HorizontalOptions=LayoutOptions.Center};
    }
}

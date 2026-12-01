using eShop.StoreCommerce;

namespace eShop.ClientApp.Views;

public sealed class CustomerCartView:ContentView
{
    private readonly CustomerCartViewModel _model;
    private readonly VerticalStackLayout _groups=new(){Spacing=10};
    private readonly Label _message=new(){FontSize=12,TextColor=Color.FromArgb("#607269")};
    private readonly bool _compact;
    private readonly Func<Task> _beforeCheckout;
    private bool _wide;
    public CustomerCartView(CustomerCartViewModel model,bool compact=false,bool initializeOnLoad=true,Func<Task> beforeCheckout=null)
    {
        BindingContext=_model=model;_compact=compact;_beforeCheckout=beforeCheckout;
        var refresh=Button("刷新",async()=>await model.InitializeAsync());refresh.HorizontalOptions=LayoutOptions.End;
        var status=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=12};
        _message.VerticalOptions=LayoutOptions.Center;status.Add(_message);status.Add(refresh,1);
        Content=new VerticalStackLayout{Spacing=8,Children={status,_groups}};
        SizeChanged+=(_,_)=>{var wide=Width>=640;if(wide!=_wide){_wide=wide;Render();}};
        model.PropertyChanged+=(_,args)=>
        {
            if(args.PropertyName is nameof(model.Groups) or nameof(model.IsWorking) or nameof(model.Message))
            {if(Dispatcher.IsDispatchRequired)Dispatcher.Dispatch(Render);else Render();}
        };
        if(initializeOnLoad)Loaded+=async(_,_)=>await model.InitializeAsync();
        Unloaded+=(_,_)=>model.Stop();
        Render();
    }
    private static Button Button(string text,Func<Task> action)
    {var button=new Button{Text=text,FontSize=13,MinimumHeightRequest=44,Padding=new Thickness(10,0),CornerRadius=8,BackgroundColor=Color.FromArgb("#F0F5F1"),TextColor=Color.FromArgb("#155E43")};button.Clicked+=async(_,_)=>await action();return button;}
    private static string Money(decimal amount,string currency)=>$"{currency} {amount:N2}";
    private void Render()
    {
        _message.Text=_model.IsWorking?"正在读取购物车…":_model.Message;_groups.Clear();
        foreach(var group in _model.Groups)
        {
            var body=new VerticalStackLayout{Spacing=8};
            body.Add(new Label{Text=group.ShopName,FontSize=16,LineBreakMode=LineBreakMode.WordWrap});
            if(group.Error is not null)body.Add(new Label{Text=group.Error,FontSize=12,TextColor=Colors.DarkOrange});
            if(group.Cart is {} cart)
            {
                foreach(var line in _compact?cart.Items.Take(2):cart.Items)
                {
                    var pictureSize=_compact?88:_wide?112:96;
                    var row=new Grid{ColumnDefinitions=[new(pictureSize),new(GridLength.Star)],ColumnSpacing=12};
                    var picture=new Image{Source=_model.Picture(group,line),WidthRequest=pictureSize,HeightRequest=pictureSize,Aspect=Aspect.AspectFit};
                    SemanticProperties.SetDescription(picture,$"{line.Name}商品图片");
                    row.Add(new Border{Content=picture,WidthRequest=pictureSize,HeightRequest=pictureSize,VerticalOptions=LayoutOptions.Start,
                        StrokeThickness=0,BackgroundColor=Color.FromArgb("#F4F7F5"),StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle{CornerRadius=8}});
                    var info=new VerticalStackLayout{Spacing=2,VerticalOptions=LayoutOptions.Center};
                    var name=new Label{Text=line.Name,FontSize=14,MaxLines=2,LineBreakMode=LineBreakMode.WordWrap};
                    ToolTipProperties.SetText(name,line.Name);info.Add(name);
                    if(line.AttributeText.Length>0)info.Add(new Label{Text=line.AttributeText,FontSize=12,TextColor=Colors.Gray});
                    if(line.BundleId.HasValue)info.Add(new Label{Text=line.Contents,FontSize=12,TextColor=Colors.Gray});
                    var price=new VerticalStackLayout{Spacing=1,VerticalOptions=LayoutOptions.Center};
                    var unit=line.BundleId.HasValue?"套":"件";
                    var editable=!_compact&&!group.HistoryOnly;
                    price.Add(new Label{Text=editable?$"{Money(line.UnitPrice,cart.CurrencyCode)} / {unit}":$"{Money(line.UnitPrice,cart.CurrencyCode)} × {line.Quantity}{unit}",FontSize=13,TextColor=Color.FromArgb("#607269")});
                    price.Add(new Label{Text=$"小计 {Money(line.Total,cart.CurrencyCode)}",FontSize=14,FontAttributes=FontAttributes.Bold});
                    var actions=new Grid{ColumnSpacing=12,RowSpacing=4,Margin=new Thickness(0,4,0,0)};
                    actions.ColumnDefinitions.Add(new(_wide?GridLength.Auto:GridLength.Star));
                    actions.RowDefinitions.Add(new(GridLength.Auto));actions.Add(price);
                    if(editable)
                    {
                        var minus=Button("−",()=>_model.ChangeAsync(group,line,line.Quantity-1));minus.IsEnabled=!_model.IsWorking&&line.Quantity>1;minus.WidthRequest=44;minus.Padding=0;
                        var plus=Button("＋",()=>_model.ChangeAsync(group,line,line.Quantity+1));plus.IsEnabled=!_model.IsWorking&&line.Quantity<999;plus.WidthRequest=44;plus.Padding=0;
                        SemanticProperties.SetDescription(minus,$"减少{line.Name}数量");SemanticProperties.SetDescription(plus,$"增加{line.Name}数量");
                        var remove=Button("移除",()=>_model.ChangeAsync(group,line,0));remove.IsEnabled=!_model.IsWorking;
                        remove.BackgroundColor=Colors.Transparent;remove.Padding=new Thickness(6,0);
                        var quantity=new Border{Padding=0,Stroke=Color.FromArgb("#DAE5DE"),BackgroundColor=Color.FromArgb("#F0F5F1"),
                            StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle{CornerRadius=8},
                            Content=new HorizontalStackLayout{Spacing=0,Children={minus,new Label{Text=line.Quantity.ToString(),FontSize=14,MinimumWidthRequest=30,HorizontalTextAlignment=TextAlignment.Center,VerticalTextAlignment=TextAlignment.Center},plus}}};
                        var controls=new HorizontalStackLayout{Spacing=6,VerticalOptions=LayoutOptions.Center,Children={quantity,remove}};
                        if(_wide){actions.ColumnDefinitions.Add(new(GridLength.Auto));actions.ColumnDefinitions.Add(new(GridLength.Star));actions.Add(controls,1);}
                        else{actions.RowDefinitions.Add(new(GridLength.Auto));actions.Add(controls,0,1);}
                    }
                    info.Add(actions);
                    if(line.Problem is not null)info.Add(new Label{Text=line.Problem,FontSize=12,TextColor=Colors.DarkOrange});
                    row.Add(info,1);body.Add(row);
                }
                if(_compact&&cart.Items.Count>2)body.Add(new Label{Text=$"本店共 {cart.Items.Count} 项",FontSize=12,TextColor=Colors.Gray});
                if(cart.CouponDiscount!=0)body.Add(new Label{Text=$"本店优惠 −{Money(cart.CouponDiscount,cart.CurrencyCode)}",FontSize=12});
                if(cart.CouponProblem is not null)body.Add(new Label{Text=cart.CouponProblem,FontSize=12,TextColor=Colors.DarkOrange});
                var footer=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=10};
                footer.Add(new Label{Text=$"本店小计 {Money(cart.Total,cart.CurrencyCode)}",FontSize=14,FontAttributes=FontAttributes.Bold,VerticalTextAlignment=TextAlignment.Center});
                var checkout=Button("结算本店",()=>_model.CheckoutAsync(group,_beforeCheckout));checkout.IsEnabled=!_model.IsWorking&&group.CanCheckout;footer.Add(checkout,1);body.Add(footer);
                if(group.HistoryOnly)body.Add(new Label{Text="本店当前不可购买。",FontSize=12,TextColor=Colors.DarkOrange});
            }
            _groups.Add(new Border{Content=body,Padding=14,Stroke=Color.FromArgb("#DAE5DE"),BackgroundColor=Colors.White,StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle{CornerRadius=12}});
        }
    }
}

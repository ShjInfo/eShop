namespace eShop.ClientApp.Views;

/// <summary>Draws only the visible branch segments for one virtualized category row.</summary>
public sealed class ShopCategoryTreeConnections:GraphicsView,IDrawable
{
    public static readonly BindableProperty NodeProperty=BindableProperty.Create(nameof(Node),typeof(ShopCategoryTreeNode),
        typeof(ShopCategoryTreeConnections),null,propertyChanged:(view,_,_)=>((ShopCategoryTreeConnections)view).Invalidate());
    public static readonly BindableProperty LineColorProperty=BindableProperty.Create(nameof(LineColor),typeof(Color),
        typeof(ShopCategoryTreeConnections),Colors.Gray,propertyChanged:(view,_,_)=>((ShopCategoryTreeConnections)view).Invalidate());
    public ShopCategoryTreeNode Node{get=>(ShopCategoryTreeNode)GetValue(NodeProperty);set=>SetValue(NodeProperty,value);}
    public Color LineColor{get=>(Color)GetValue(LineColorProperty);set=>SetValue(LineColorProperty,value);}
    public ShopCategoryTreeConnections(){Drawable=this;InputTransparent=true;}
    public void Draw(ICanvas canvas,RectF dirtyRect)
    {
        if(Node is not {} node)return;
        const float axis=24; // 4px row padding + the center of the 40px expand column.
        const float jointY=26; // Center of the 44px title row, below its 4px padding.
        var step=ShopCategoryTreeNode.LevelIndent;
        canvas.StrokeColor=LineColor.WithAlpha(0.65f);canvas.StrokeSize=1.25f;
        foreach(var level in node.ContinuingAncestorLevels)
        {
            var x=axis+level*step;canvas.DrawLine(x,0,x,dirtyRect.Height);
        }
        if(node.Depth>0)
        {
            var parentX=axis+(node.Depth-1)*step;
            canvas.DrawLine(parentX,0,parentX,node.HasFollowingSibling?dirtyRect.Height:jointY);
            // Branches stop at the expand button (or just before the text on leaves).
            var endX=4+node.Depth*step+(node.HasChildren?0:44);
            canvas.DrawLine(parentX,jointY,endX,jointY);
        }
        if(node.HasVisibleChildren)
        {
            var x=axis+node.Depth*step;
            canvas.DrawLine(x,48,x,dirtyRect.Height);
        }
    }
}

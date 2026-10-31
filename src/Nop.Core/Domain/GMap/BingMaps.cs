using System;
using System.Drawing;
/// <summary>
/// http://wenku.baidu.com/view/47326988a0116c175f0e48eb.html
/// Bing Maps切片URL格式为：http://{0}{1}.ortho.tiles.virtualearth.net/tiles/{0}{2}.{3}?g={4},
/// 参数{0}取值范围为{a,r,h},表示地较长形式。bing Maps提供卫星地图（a）普通地图（r）和混合地图(h)，参数{1}取值为{0，1，2，3}，代表4个Bing Maps的服
/// 务器，参数{2}表示地图切片的键值，可以通过位置和需要显示的尺度计算得出；参数{3}取值范围{png,jpeg,jpg},表示图片类型；参数{4}是当地图的版本，一直
/// 在变化中。<img  src="http://ak.dynamic.t2.tiles.virtualearth.net/comp/ch/1302?mkt=en-us&ur=CN&it=G,VE,BX,L,LA&shading=hill&og=23&n=z" border="0"/>
/// width="256" height="256" style="left: 768px; top: 512px; width: 256px; height: 256px; border-top-color: currentColor;
/// border-right-color: currentColor; border-bottom-color: currentColor; border-left-color: currentColor; border-top-width: 0px; border-right-width: 0px;
/// border-bottom-width: 0px; border-left-width: 0px; border-top-style: none; border-right-style: none; border-bottom-style: none; border-left-style: none; position: absolute;"
/// </summary>
using System.Net;
using System.Web.UI.WebControls;

namespace bingMaps
{

    public class GetMaps
    {
        public const double MaxLatitude = 84.0;
        public const double MinLatitude = 0;
        public const double MinLongitude = -180.0;
        public const double MaxLongitude = 180.0;
        public GetMaps()
        {
            //var  pixelX = ((Longitude + 180) / 360) * 256 * 2 ^ level;
            //var  pixelY = (0.5 - log(1 + sin(Latitude * PI / 180)) / (1 - sin(Latitude * PI / 180))) / (4 * PI) * 256 * 2 ^ level;
            //var tileX = floor(pixelX / 256);
            //var tileY = floor(pixelY / 256);

        }
        private double Clip(double cur, double min, double Max)
        {
            return cur < min ? min : (cur > Max ? Max : cur);
        }
        public void calc(double[] bbox, double width, double height,double longitude, double latitude)
        {
            double latRate = bbox[3] - bbox[1] / (MaxLatitude - MinLatitude);
            double lonRate = bbox[2] - bbox[0] / (MaxLongitude - MinLongitude);
            double rate = (lonRate > latRate) ? lonRate : latRate;
            double dis = (double)Math.Max(width, height);
            double wholeDis = dis / rate; 
            int levelOfDetail = (int)Math.Log(wholeDis / 256, 2);//放大级别

            double x = (longitude + 180) / 360;
            double sinLatitude = Math.Sin(latitude * Math.PI / 180);
            double y = 0.5 - Math.Log((1 + sinLatitude) / (1 - sinLatitude)) / (4 * Math.PI);
            uint mapSize = (uint)256 << levelOfDetail;
            int pixelX = (int)Clip(x * mapSize + 0.5, 0, mapSize - 1);
            int pixelY = (int)Clip(y * mapSize + 0.5, 0, mapSize - 1);

        }
        public Bitmap getbitmap(int imagWidth, int imageHeight)
        {
            Bitmap bitmap = new Bitmap(imageWidth, imageHeight);
            Graphics g = Graphics.FromImage(bitmap);
            for (int i = minTileY; i <= maxTileY; i++)
            {
                for (int j = minTileX; j <= maxTileX; j++)
                {
                    string keys = TileXYToQuadKey(j, i, levelOfDetail);
                    string url = "http://a1.ortho.tiles.virtualearth.net/tiles/a" + keys + ".png?g = 50";
                    WebRequest wr = WebRequest.Create(url);
                    WebResponse res = wr.GetResponse();
                    Image img = new Bitmap(res.GetResponseStream());
                    int pX = (j - minTileX) * mapSize;
                    int pY = (i - minTileY) * mapSize;
                    g.DrawImage(img, new Point(pX, pY));
                }
            }
        }
    }

}
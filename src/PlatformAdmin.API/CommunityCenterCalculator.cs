using eShop.Community;

namespace eShop.PlatformAdmin.API;

internal static class CommunityCenterCalculator
{
    internal static bool Valid(CommunityCenter p)=>p.Latitude is {} lat&&p.Longitude is {} lng&&
        double.IsFinite(lat)&&double.IsFinite(lng)&&Math.Abs(lat)<=90&&Math.Abs(lng)<=180&&(lat!=0||lng!=0);

    // A spherical mean keeps shops around the date line on the correct side of the earth.
    internal static CommunityCenter? Calculate(IEnumerable<CommunityCenter> locations)
    {
        var points=locations.Where(Valid).ToArray();
        if(points.Length==0)return null;
        if(points.Length==1)return points[0];
        double x=0,y=0,z=0;
        foreach(var p in points){var lat=p.Latitude!.Value*Math.PI/180;var lng=p.Longitude!.Value*Math.PI/180;
            x+=Math.Cos(lat)*Math.Cos(lng);y+=Math.Cos(lat)*Math.Sin(lng);z+=Math.Sin(lat);}
        if(Math.Sqrt(x*x+y*y+z*z)/points.Length<1e-10)return null;
        var result=new CommunityCenter(Math.Atan2(z,Math.Sqrt(x*x+y*y))*180/Math.PI,Math.Atan2(y,x)*180/Math.PI);
        return Valid(result)?result:null;
    }
}

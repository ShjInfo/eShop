using System.Globalization;

namespace eShop.WebApp.Services.Workspace;

public sealed record StreetMapFestival(string Name,DateOnly Date,int DaysLeft);
public sealed record StreetMapCalendarSnapshot(DateTimeOffset ServerNow,DateOnly Today,StreetMapFestival? Festival);

public static class StreetMapCalendar
{
    public static StreetMapCalendarSnapshot Read(DateTimeOffset now)
    {
        var today=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime);
        if(today.Year is <1902 or >2098)return new(now,today,null);
        var calendar=new ChineseLunisolarCalendar();
        var dates=new List<(string Name,DateOnly Date)>();
        for(var year=today.Year-1;year<=today.Year+1;year++)
        {
            foreach(var (name,month,day) in new (string,int,int)[]{("春节",1,1),("元宵节",1,15),("端午节",5,5),("七夕",7,7),("中秋节",8,15),("重阳节",9,9),("腊八节",12,8)})
                dates.Add((name,LunarDate(calendar,year,month,day)));
            dates.Add(("除夕",LunarDate(calendar,year,1,1).AddDays(-1)));
            dates.Add(("清明节",SolarDate(year,4,15)));
            dates.Add(("冬至",SolarDate(year,12,270)));
        }
        var next=dates.Where(item=>item.Date>=today).OrderBy(item=>item.Date).First();
        return new(now,today,new(next.Name,next.Date,next.Date.DayNumber-today.DayNumber));
    }
    private static DateOnly LunarDate(ChineseLunisolarCalendar calendar,int year,int month,int day)
    {
        // GetMonth/ToDateTime count the intercalary month as an additional ordinal month.
        var leap=calendar.GetLeapMonth(year);
        if(leap>0&&month>=leap)month++;
        return DateOnly.FromDateTime(calendar.ToDateTime(year,month,day,0,0,0,0));
    }
    // Day-resolution solar-term dates in UTC+8. Solar apparent longitude equations:
    // NOAA/Meeus, https://gml.noaa.gov/grad/solcalc/calcdetails.html .
    // This computes the actual annual crossing, rather than fixing Qingming to April 4/5.
    private static DateOnly SolarDate(int year,int month,double target)
    {
        var start=new DateTimeOffset(year,month,month==4?3:20,0,0,0,TimeSpan.Zero);
        var low=0d;var high=4d;
        for(var i=0;i<40;i++)
        {
            var mid=(low+high)/2;
            var t=(start.AddDays(mid).ToUnixTimeSeconds()/86400d+2440587.5-2451545)/36525;
            var mean=280.46646+t*(36000.76983+.0003032*t);
            var anomaly=357.52911+t*(35999.05029-.0001537*t);
            static double Sin(double degrees)=>Math.Sin(degrees*Math.PI/180);
            var center=Sin(anomaly)*(1.914602-t*(.004817+.000014*t))+Sin(2*anomaly)*(.019993-.000101*t)+Sin(3*anomaly)*.000289;
            var longitude=(mean+center-.00569-.00478*Sin(125.04-1934.136*t))%360;
            if(longitude<0)longitude+=360;
            if(longitude<target)low=mid;else high=mid;
        }
        return DateOnly.FromDateTime(start.AddDays((low+high)/2).ToOffset(TimeSpan.FromHours(8)).DateTime);
    }
}

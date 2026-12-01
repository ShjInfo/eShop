namespace eShop.ClientApp.Services.Shops;

internal static class StreetMapDatePreference
{
    private static bool? _lunar;
    internal static bool Lunar
    {
        get { if(_lunar.HasValue)return _lunar.Value;try{return (_lunar=Preferences.Default.Get("street-calendar-lunar",false)).Value;}catch{return (_lunar=false).Value;} }
        set { _lunar=value;try{Preferences.Default.Set("street-calendar-lunar",value);}catch(Exception e){System.Diagnostics.Debug.WriteLine($"Calendar preference: {e.GetType().Name}");} }
    }
}

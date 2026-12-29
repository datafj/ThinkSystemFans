using System.Windows.Media;
using Brush=System.Windows.Media.Brush;
using Color=System.Windows.Media.Color;

namespace ThinkSystemFans;

sealed record TemperatureDisplay(Brush Ink,string Hint)
{
    static Brush Paint(byte r,byte g,byte b)
    {
        var brush=new SolidColorBrush(Color.FromRgb(r,g,b));
        brush.Freeze();
        return brush;
    }

    static readonly Brush Normal=Paint(8,108,112);
    static readonly Brush Warm=Paint(192,65,50);
    static readonly Brush Hot=Paint(135,0,31);
    static readonly Brush Neutral=Paint(81,101,120);

    internal static TemperatureDisplay For(string name,double? value,TemperatureBands? profiles=null)
    {
        if(value is not (>0 and <=125))return new(Neutral,"No valid temperature");
        var (warm,hot)=(profiles??TemperatureBands.Default).For(name);
        if(hot==0)return new(Neutral,"No temperature range defined");
        var (ink,status)=value>=hot?(Hot,"Hot"):value>=warm?(Warm,"Warm"):(Normal,"Good");
        return new(ink,$"{status}  ·  Warm ≥ {warm} °C  ·  Hot ≥ {hot} °C");
    }
}

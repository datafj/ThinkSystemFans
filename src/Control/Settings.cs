using System.Text.RegularExpressions;

namespace ThinkSystemFans;

readonly record struct Band(int Warm,int Hot)
{
    internal bool Valid=>Warm>=1 && Warm<Hot && Hot<=125;
}

sealed record TemperatureBands(Band CPU,Band DIMM,Band PCH,Band Ambient,Band Exhaust,Band SSD,Band HDD)
{
    public Band GPU {get;init;}=new(75,85);
    internal static TemperatureBands Default {get;}=new(new(65,75),new(70,80),new(65,75),
        new(28,35),new(45,65),new(60,70),new(45,55));
    internal static readonly string[] Types=[nameof(CPU),nameof(DIMM),nameof(PCH),nameof(Ambient),
        nameof(Exhaust),nameof(SSD),nameof(HDD),nameof(GPU)];
    internal Band For(string name)
    {
        var group=name.Split(' ',2)[0].TrimEnd("0123456789".ToCharArray()).ToUpperInvariant();
        return group switch
        {
            "CPU"=>CPU,
            "DIMM"=>DIMM,
            "PCH"=>PCH,
            "AMBIENT"=>Ambient,
            "EXHAUST"=>Exhaust,
            "GPU"=>GPU,
            "SSD"=>SSD,
            "HDD"=>HDD,
            _=>default
        };
    }

}
record ThermalState(List<Reading> WarmReadings,Reading? Hot,Reading? NearWarm)
{
    public Reading? Warm=>WarmReadings.FirstOrDefault();
}
record Settings(int Minimum,int CoolMinutes,int Increase,int WaitSeconds=180)
{
    public static Settings Default => new(20,5,5);
    public int CoolingMargin {get;init;}=2;
    public int WarmSeconds {get;init;}=30;
    internal static Settings Load(string json)
    {
        using var doc=JsonDocument.Parse(json);
        var settings=doc.RootElement.Deserialize<Settings>()??throw new InvalidDataException();
        // Recognize old files without changing a 60-second wait saved in the new editor.
        if(settings.WaitSeconds==60 && !doc.RootElement.TryGetProperty(nameof(CoolingMargin),out _) &&
            !doc.RootElement.TryGetProperty(nameof(WarmSeconds),out _))
            settings=settings with{WaitSeconds=Default.WaitSeconds};
        settings.Validate();
        return settings;
    }
    public TemperatureBands Profiles {get;init;}=TemperatureBands.Default;
    public int PollSeconds {get;init;}=10;
    public int WatchdogSeconds {get;init;}=25;
    public int HotSeconds {get;init;}=30;
    public int Reduction {get;init;}=1;
    public int HistoryDays {get;init;}=7;
    internal int GapMilliseconds=>PollSeconds*1500;
    public void Validate()
    {
        if(Profiles==null || TemperatureBands.Types.Any(type=>!Profiles.For(type).Valid))
            throw new InvalidDataException("Invalid temperature profiles.");
        if(Minimum is <0 or >100 || CoolMinutes is <1 or >60 || Increase is <1 or >100 ||
            WaitSeconds is <10 or >600 || PollSeconds is <5 or >60 || WatchdogSeconds is <15 or >180 ||
            HotSeconds is <5 or >300 || Reduction is <1 or >100 || HistoryDays is <1 or >30 ||
            CoolingMargin is <0 or >10 || WarmSeconds is <0 or >300)
            throw new InvalidDataException("Adaptive settings outside the allowed range.");
        if(WatchdogSeconds<PollSeconds+10)
            throw new InvalidDataException("Set the watchdog at least 10 seconds longer than the polling interval.");
    }

    public static string? Group(string name) =>
        name.StartsWith("HDD ") || name.StartsWith("SSD ") ? "Drive" :
        Regex.Match(name, @"^(CPU|DIMM|PCH|Ambient|Exhaust|GPU|Drive)(?=[ \d])", RegexOptions.IgnoreCase).Value
            is { Length: >0 } group ? group : null;

    public ThermalState Check(Reading[] rows) => Check(rows,out _);

    internal ThermalState Check(Reading[] rows,out HashSet<string> inventory)
    {
        Validate();
        // Exhaust is telemetry only, including when it disappears between samples.
        var all=new Dictionary<string,Reading>(StringComparer.OrdinalIgnoreCase);
        foreach(var r in rows)
        {
            if(string.Equals(Group(r.Name),"Exhaust",StringComparison.OrdinalIgnoreCase))continue;
            if(!all.TryAdd(r.Name,r))throw new InvalidDataException($"Duplicate sensor {r.Name}");
        }
        inventory=all.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var name in new[]{"PCH Temp","Ambient Temp"})
            if(!all.TryGetValue(name,out var row) || row.Unit!="°C")
                throw new InvalidDataException($"Missing {name}");
        // HardwareInventory supplies a failed reading for each populated slot without a sensor.
        foreach(var type in new[]{"CPU","DIMM"})
            if(!all.Values.Any(r=>r.Unit=="°C" && HardwareInventory.IsSlotTemperature(r.Name,type)))
                throw new InvalidDataException($"Missing {type} temperatures");
        var fans=all.Values.Where(r=>r.Unit!="°C").ToArray();
        if(!fans.Any(r=>Regex.IsMatch(r.Name,@"^Fan\s*\d+\s+Tach$",RegexOptions.IgnoreCase)))
            throw new InvalidDataException("Missing system fan feedback.");
        foreach(var fan in fans)
            if(fan.Unit is not ("RPM" or "%") || !Valid(fan))
                throw new InvalidDataException($"Check {fan.Name}");
        List<Reading> warm=[];
        Reading? hot=null,nearWarm=null;
        foreach(var r in all.Values.Where(x=>x.Unit=="°C"))
        {
            var group=Group(r.Name);
            if(group==null)continue;
            if(!Valid(r))throw new InvalidDataException($"Check {r.Name}");
            var bands=Profiles.For(r.Name);
            if(bands.Hot==0)
            {
                if(group=="Drive" && r.Value>=48)
                    throw new InvalidDataException($"{r.Name} reached its stop limit at {r.Value} °C.");
                continue;
            }
            if(r.Value>=bands.Hot)hot??=r;
            else if(r.Value>=bands.Warm)warm.Add(r);
            else if(r.Value>bands.Warm-CoolingMargin)nearWarm??=r;
        }
        return new(warm,hot,nearWarm);
    }
    public static bool Valid(Reading r) => r.Error == null && r.Value > 0 &&
        r.Value <= (r.Unit switch {"%" => 100, "RPM" => 60000, _ => 125});
}

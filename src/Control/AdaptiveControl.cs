namespace ThinkSystemFans;

// One instance per supervised session. Elapsed time is monotonic.
sealed class AdaptiveControl(Settings settings,int? startingDuty=null)
{
    int duty=Math.Max(settings.Minimum,startingDuty??0);
    long? coolSince,hotSince,lastAt,lastChange;
    readonly Dictionary<string,long> warmSince=new(StringComparer.OrdinalIgnoreCase);
    HashSet<string>? inventory;
    public string? Reason {get;private set;}

    public void UpdateSettings(Settings next)
    {
        if(settings==next)return;
        next.Validate();
        if(next.Profiles!=settings.Profiles || next.CoolingMargin!=settings.CoolingMargin)coolSince=null;
        if(next.Profiles!=settings.Profiles)warmSince.Clear();
        // Keep the current demand and emergency timer. Lower floors take effect gradually.
        if(duty<next.Minimum)
        {
            duty=next.Minimum;
            lastChange=coolSince=null;
        }
        settings=next;
    }

    // Reset the interval from the completed write, excluding watchdog startup and IPMI latency.
    public void Written(long now)
    {
        lastChange=now;
        if(hotSince!=null)hotSince=now;
    }

    public (int Duty,string Action) Step(Reading[] rows,long now)
    {
        var state=settings.Check(rows,out var names);
        bool changed=inventory!=null && !inventory.SetEquals(names);
        if(changed)
        {
            // Windows re-enumerates disks and GPUs on every poll. An unreadable device or
            // failed enumeration supplies an invalid reading and fails Check above.
            foreach(var name in inventory!)
                if(!names.Contains(name) && Settings.Group(name) is not ("Drive" or "GPU"))
                    throw new InvalidDataException($"Lost sensor {name}.");
            coolSince=null;
        }
        inventory=names;
        if(lastAt!=null && now-lastAt>settings.GapMilliseconds)
        {
            coolSince=null;
            warmSince.Clear();
        }
        lastAt=now;
        lastChange??=now;
        Reason=null;

        if(state.Hot is {} hot)
        {
            warmSince.Clear();
            coolSince=null;
            hotSince??=now;
            long remaining=settings.HotSeconds*1000L-(now-hotSince.Value);
            if(remaining<=0)
                throw new InvalidDataException($"Still Hot after {settings.HotSeconds} seconds at full duty. {hot.Name} is {hot.Value} °C.");
            duty=100;
            lastChange=now;
            Reason=$"{hot.Name} is Hot at {hot.Value} °C. Full duty. Recovery if still Hot in {(remaining+999)/1000} s.";
            return (duty,"Hot");
        }
        hotSince=null;
        foreach(var name in warmSince.Keys.ToArray())
            if(!state.WarmReadings.Any(r=>string.Equals(r.Name,name,StringComparison.OrdinalIgnoreCase)))
                warmSince.Remove(name);
        foreach(var r in state.WarmReadings)warmSince.TryAdd(r.Name,now);
        if(state.WarmReadings.MinBy(r=>warmSince[r.Name]) is {} warm)
        {
            coolSince=null;
            var sensor=$"{warm.Name} is Warm at {warm.Value} °C.";
            long confirmation=settings.WarmSeconds*1000L-(now-warmSince[warm.Name]);
            long remaining=Math.Max(confirmation,settings.WaitSeconds*1000L-(now-lastChange.Value));
            if(duty==100)
            {
                Reason=$"{sensor} Already at full duty.";
                return (duty,"Maximum");
            }
            if(remaining>0)
            {
                Reason=confirmation>0
                    ?$"{sensor} Confirming for {(confirmation+999)/1000} more s. Holding {duty}%."
                    :$"{sensor} Holding {duty}% for at least {(remaining+999)/1000} s before another increase.";
                return (duty,"Waiting");
            }
            duty=Math.Min(100,duty+settings.Increase);
            lastChange=now;
            Reason=$"{sensor} Increased duty to {duty}%.";
            return (duty,"Cooling");
        }
        if(state.NearWarm is {} near)
        {
            coolSince=null;
            int target=settings.Profiles.For(near.Name).Warm-settings.CoolingMargin;
            Reason=$"{near.Name} is {near.Value} °C. Holding {duty}% until it cools to {target} °C or below.";
            return (duty,"Stable");
        }
        coolSince??=now;
        if(changed)
        {
            Reason="Hardware changed. Updated sensors and verified cooling feedback.";
            return (duty,"Rechecked");
        }
        if(duty>settings.Minimum && now-coolSince.Value>=settings.CoolMinutes*60000L)
        {
            duty=Math.Max(settings.Minimum,duty-settings.Reduction);
            coolSince=lastChange=now;
            return (duty,"Reducing");
        }
        return (duty,duty==settings.Minimum?"Minimum":"Stable");
    }

    public int Delay(long start,long now)
    {
        long next=start+settings.PollSeconds*1000L;
        if(hotSince is long hot)next=Math.Min(next,hot+settings.HotSeconds*1000L);
        return (int)Math.Max(0,next-now);
    }
}

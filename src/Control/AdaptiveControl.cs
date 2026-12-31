namespace ThinkSystemFans;

// One instance per supervised session. Elapsed time is monotonic.
sealed class AdaptiveControl(Settings settings,int? startingDuty=null)
{
    int duty=Math.Max(settings.Minimum,startingDuty??0);
    const int RecoveryStep=5;
    const long RecoveryIntervalMs=60000;
    int? beforeHot;
    long? coolSince,hotSince,lastAt,lastChange;
    const long PeripheralGraceMs=60000;
    long? missingSince;
    bool boardMissing;
    readonly Dictionary<string,long> warmSince=new(StringComparer.OrdinalIgnoreCase);
    HashSet<string>? inventory;
    public string? Reason {get;private set;}

    public void UpdateSettings(Settings next)
    {
        if(settings==next)return;
        next.Validate();
        if(next.Profiles!=settings.Profiles || next.CoolingMargin!=settings.CoolingMargin)coolSince=null;
        if(next.Profiles!=settings.Profiles)warmSince.Clear();
        // Keep the current demand and warning timer. Lower floors take effect gradually.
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
        // Before the first write, incomplete hardware checks block activation.
        try {return Evaluate(rows,now);}
        catch(InvalidDataException ex) when(inventory!=null) {return FullSpeed(now,ex.Message);}
    }

    internal (int Duty,string Action) FullSpeed(long now,string problem)
    {
        duty=100;
        lastChange=now;
        coolSince=null;
        warmSince.Clear();
        Reason=$"{problem.TrimEnd('.')}. Requesting 100% while retrying. Check cooling.";
        return (duty,"Check sensors");
    }

    (int Duty,string Action) Evaluate(Reading[] rows,long now)
    {
        var state=settings.Check(rows,out var names,running:inventory!=null);
        var missingTemp=rows.FirstOrDefault(r=>r.Unit=="°C" && r.Value==null &&
            Settings.Group(r.Name) is "CPU" or "DIMM" or "PCH" or "Ambient");
        var peripheral=rows.FirstOrDefault(r=>r.Unit=="°C" && r.Value==null &&
            Settings.Group(r.Name) is "Drive" or "GPU");
        bool repeated=boardMissing && missingTemp!=null;
        boardMissing=missingTemp!=null;
        if(peripheral!=null)missingSince??=now;
        else missingSince=null;
        if(boardMissing || peripheral!=null)coolSince=null;
        bool changed=inventory!=null && !inventory.SetEquals(names);
        if(changed)
        {
            // Windows re-enumerates disks and GPUs on every poll.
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
        Reason=null;

        if(state.Hot is {} hot)
        {
            // A second spike before recovery completes must not replace the
            // original target with a temporarily elevated request.
            if(duty<100 && (lastChange!=null || startingDuty!=null))beforeHot??=duty;
            warmSince.Clear();
            coolSince=null;
            hotSince??=now;
            long remaining=settings.HotSeconds*1000L-(now-hotSince.Value);
            duty=100;
            lastChange=now;
            if(remaining<=0)
            {
                Reason=$"Warning: {hot.Name} is still Hot at {hot.Value} °C after {settings.HotSeconds} s at 100%. Check cooling immediately.";
                return (duty,"Still Hot");
            }
            Reason=$"{hot.Name} is Hot at {hot.Value} °C. Holding 100%.";
            return (duty,"Hot");
        }
        hotSince=null;
        lastChange??=now;
        if(repeated)return FullSpeed(now,$"{missingTemp!.Name} is still unavailable");
        if(missingSince is long since && now-since>=PeripheralGraceMs)
        {
            duty=100;
            lastChange=now;
            warmSince.Clear();
            Reason=$"{peripheral!.Name} unavailable. Incomplete readings for at least 60 seconds. Holding 100%.";
            return (duty,"Sensor fallback");
        }
        var result=Adjust(state,changed,now,lastChange.Value);
        if(missingTemp==null && peripheral==null)return result;
        Reason=$"{(missingTemp??peripheral)!.Name} unavailable. Retrying without slowing fans. {Reason}".TrimEnd();
        return (duty,"Sensor retry");
    }

    (int Duty,string Action) Adjust(ThermalState state,bool changed,long now,long changedAt)
    {
        foreach(var name in warmSince.Keys.ToArray())
            if(!state.WarmReadings.Any(r=>string.Equals(r.Name,name,StringComparison.OrdinalIgnoreCase)))
                warmSince.Remove(name);
        foreach(var r in state.WarmReadings)warmSince.TryAdd(r.Name,now);
        if(state.WarmReadings.MinBy(r=>warmSince[r.Name]) is {} warm)
        {
            coolSince=null;
            var sensor=$"{warm.Name} is Warm at {warm.Value} °C.";
            long confirmation=settings.WarmSeconds*1000L-(now-warmSince[warm.Name]);
            long remaining=Math.Max(confirmation,settings.WaitSeconds*1000L-(now-changedAt));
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
        if(boardMissing || missingSince!=null)return (duty,"Sensor retry");
        coolSince??=now;
        if(changed)
        {
            Reason="Hardware changed. Updated sensors and verified cooling feedback.";
            return (duty,"Rechecked");
        }
        bool cooled=now-coolSince.Value>=settings.CoolMinutes*60000L;
        if(beforeHot is int previous)
        {
            int target=Math.Max(previous,settings.Minimum);
            if(duty<=target)beforeHot=null;
            else
            {
                // Keep the continuous cool interval across accelerated steps.
                // All existing pauses (including missing readings) reset it.
                if(cooled && now-changedAt>=RecoveryIntervalMs)
                {
                    duty=Math.Max(target,duty-RecoveryStep);
                    lastChange=now;
                    if(duty==target)
                    {
                        beforeHot=null;
                        coolSince=now;
                        Reason=$"Returned to {duty}% after Hot. Normal reductions resume after the next cool interval.";
                        return (duty,"Recovered");
                    }
                }
                Reason=cooled
                    ?$"Returning to {target}% after Hot. Reducing by {RecoveryStep}% per minute while cool."
                    :$"Waiting for {settings.CoolMinutes} min of cooling before returning to {target}% after Hot.";
                return (duty,"Recovering");
            }
        }
        if(duty>settings.Minimum && cooled)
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
        if(hotSince is long hot && start<hot+settings.HotSeconds*1000L)
            next=Math.Min(next,hot+settings.HotSeconds*1000L);
        if(missingSince is long missing && start<missing+PeripheralGraceMs && duty<100)
            next=Math.Min(next,missing+PeripheralGraceMs);
        if(boardMissing)next=Math.Min(next,start+5000);
        return (int)Math.Max(0,next-now);
    }
}

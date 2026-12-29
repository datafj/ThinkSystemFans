namespace ThinkSystemFans;

sealed record SavedDuty(int Duty,bool Resume)
{
    public ServerInfo? Server {get;init;}
    internal static bool StablePair(Sample? previous,Sample current,int pollSeconds=10) =>
        previous is {Duty:>=0 and <=100,Action:"Stable" or "Minimum",Error:null} &&
        current is {Action:"Stable" or "Minimum",Error:null} && previous.Duty==current.Duty &&
        (current.At-previous.At).TotalSeconds>=pollSeconds*0.5 &&
        (current.At-previous.At).TotalSeconds<=pollSeconds*1.5;

    // Upgrade from versions that recorded successful commands only in standalone history.
    internal static SavedDuty? FromHistory(Sample[] samples,Settings? settings=null)
    {
        int index=Array.FindLastIndex(samples,s=>s.Duty!=null);
        if(index<0 || samples[index].Duty is not (>=0 and <=100))return null;
        var last=samples[index];
        settings??=Settings.Default;
        bool resume=index>0 && index==samples.Length-2 && StablePair(samples[index-1],last,settings.PollSeconds) &&
            samples[^1].Error=="Stopped. Watchdog stopped. Manual fan duty may persist without supervision." &&
            (samples[^1].At-last.At).TotalSeconds>=0 && (samples[^1].At-last.At).TotalSeconds<=settings.WatchdogSeconds;
        return new(last.Duty!.Value,resume){Server=last.Server};
    }
}

sealed class DutyMemory(string path)
{
    volatile SavedDuty? current;
    public int StartingDuty(Settings settings)=>Math.Max(settings.Minimum,current?.Duty??0);
    public bool CanResume=>current?.Resume==true;
    public bool Matches(ServerInfo info)=>current?.Server is {} previous ? previous==info :
        // Only this platform could create a pre-upgrade duty file.
        info is {Model:"ThinkSystem ST550",Firmware:"10.40"} && info.Supported;
    public string? Warning {get;private set;}

    public void Load(SavedDuty? legacy)
    {
        try
        {
            var state=JsonSerializer.Deserialize<SavedDuty>(File.ReadAllText(path),
                new JsonSerializerOptions{RespectRequiredConstructorParameters=true});
            if(state is not {Duty:>=0 and <=100})throw new InvalidDataException();
            current=state;
        }
        catch(FileNotFoundException){current=legacy;}
        catch(DirectoryNotFoundException){current=legacy;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            current=null;
            Warning="Saved fan duty unavailable. Automatic start skipped.";
        }
    }

    // Consume the previous clean exit before any control attempt. A crash or recovery
    // must never leave the next launch armed for automatic control.
    public void Begin()
    {
        if(current is {Resume:true} state)Write(state with{Resume=false});
    }

    public void Save(int duty,bool resume=false,ServerInfo? server=null)
    {
        try {Write(new(duty,resume){Server=server});}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            // A storage failure during control must not trigger XCC recovery.
            current=new(duty,false);
            Warning="Could not save fan duty. Automatic start may be unavailable.";
        }
    }

    void Write(SavedDuty state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path+".tmp",JsonSerializer.Serialize(state));
        File.Move(path+".tmp",path,true);
        current=state;
        Warning=null;
    }
}

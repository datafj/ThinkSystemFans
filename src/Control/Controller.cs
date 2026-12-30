using System.Security.Principal;

namespace ThinkSystemFans;

sealed class Controller(bool demo, bool client, Action<Sample> publish)
{
    public static bool Elevated => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    readonly CancellationTokenSource quit=new();
    readonly AutoResetEvent wake=new(false);
    readonly DriveMonitor.ControlScan drives=new(()=>Task.Run(DriveMonitor.Read));
    volatile bool requested;
    volatile Settings policy=Settings.Default;
    DutyMemory? memory;
    SavedDuty? legacy;
    bool allowResume;
    public void PrepareStartup(DutyMemory store,SavedDuty? previous,Settings settings,bool resume)
    {
        memory=store;
        legacy=previous;
        policy=settings;
        allowResume=resume;
    }
    public volatile bool Running;
    public bool Pending => Running || requested;
    ServerInfo? approved;
    public void Start(Settings settings,ServerInfo server)
    {
        if (demo || client || !Elevated || Pending || !server.Supported) throw new InvalidOperationException("Control unavailable.");
        UpdateSettings(settings);
        approved=server;
        requested=true;
        wake.Set();
    }
    public void UpdateSettings(Settings settings)
    {
        settings.Validate();
        var old=policy;
        policy=settings;
        if(old.PollSeconds!=settings.PollSeconds || old.HotSeconds!=settings.HotSeconds ||
            old.WatchdogSeconds!=settings.WatchdogSeconds)wake.Set();
    }
    public void Restore() { requested=false; wake.Set(); }
    public void Stop() { quit.Cancel(); wake.Set(); }
    public void Run()
    {
        try { RunLoop(); }
        catch(Exception ex){publish(new(DateTimeOffset.Now,[],null,"Monitor stopped. "+ex.Message+" If the service is active, use --client."));}
    }
    void RunLoop()
    {
        using var mutex=client || demo ? null : new Mutex(false,@"Global\ThinkSystemFansController");
        if (!client && !demo)
        {
            bool acquired;
            // Allow the standard window to release ownership during a UAC relaunch.
            try {acquired=mutex!.WaitOne(2500);} catch(AbandonedMutexException){ acquired=true; }
            if (!acquired) {publish(new(DateTimeOffset.Now,[],null,"Controller already running. Use --client for the service."));return;}
        }
        Ipmi? ipmi=null;
        try
        {
            if(!client && !demo && memory!=null)
            {
                memory.Load(legacy);
                if(allowResume && Elevated && memory.CanResume && !quit.IsCancellationRequested)
                {
                    policy.Validate();
                    requested=true;
                }
            }
            while (!quit.IsCancellationRequested)
            {
                var start=Environment.TickCount64;
                try
                {
                    if (client) publish(MonitorService.Fetch());
                    else if (demo) publish(Demo(DateTimeOffset.Now));
                    else
                    {
                        if (requested)
                        {
                            Running=true;
                            try
                            {
                                memory?.Begin();
                                ipmi?.Dispose();
                                ipmi=null;
                                using var bmc=new Ipmi();
                                var server=bmc.Verify();
                                if(approved!=null ? approved!=server : memory?.Matches(server)!=true)
                                    throw new IOException("Server model or firmware changed. Confirm command compatibility before starting control manually.");
                                Control(bmc,server);
                            }
                            finally { requested=false; Running=false; }
                        }
                        else
                        {
                            ipmi??=new Ipmi();
                            var rows=ipmi.ReadAll();
                            publish(new(DateTimeOffset.Now,rows,Server:ipmi.Identify()));
                            if (!rows.Any(x=>Settings.Group(x.Name)=="CPU" && Settings.Valid(x))) {ipmi.Dispose();ipmi=null;}
                        }
                    }
                }
                catch(Exception ex)
                {
                    ipmi?.Dispose();ipmi=null;
                    // The Windows storage stack can work without permission to query XCC.
                    publish(new(DateTimeOffset.Now,client||demo?[]:DriveMonitor.Read(),null,ex.Message));
                }
                if(!quit.IsCancellationRequested) wake.WaitOne((int)Math.Max(0,policy.PollSeconds*1000L-(Environment.TickCount64-start)));
            }
        }
        finally {ipmi?.Dispose();mutex?.ReleaseMutex();}
    }
    internal static void CheckSampleAge(long elapsedMs)
    {
        if(elapsedMs>18000)
            throw new InvalidDataException($"Sensor sample is {elapsedMs/1000.0:F1} seconds old (18-second limit).");
    }

    internal static bool TrySetDuty(Action<int> write,int duty,Func<bool> cancelled,Action wait,out string? failure)
    {
        failure=null;
        for(int attempt=1;attempt<=3;attempt++)
        {
            if(cancelled())return false;
            try {write(duty);return true;}
            catch(Exception ex)
            {
                if(attempt==3)
                {
                    failure=$"Fan command failed three times. {ex.Message}";
                    return false;
                }
                wait();
            }
        }
        return false;
    }

    void Control(Ipmi bmc,ServerInfo server)
    {
        var guard=new Watchdog();
        int? last=null;
        string reason="Stopped.";
        bool cleanExit=false,commandsFailed=false;
        var initial=policy;
        var adaptive=new AdaptiveControl(initial,memory?.StartingDuty(initial));
        Sample? previous=null;
        bool stable=false;
        try
        {
            while(requested && !quit.IsCancellationRequested)
            {
                long start=Environment.TickCount64;
                var settings=policy;
                Reading[] rows=[];
                int duty;
                string action;
                try
                {
                    rows=last==null?bmc.ReadAll():bmc.ReadAll(()=>drives.Read(3500));
                    CheckSampleAge(Environment.TickCount64-start);
                    adaptive.UpdateSettings(settings);
                    (duty,action)=adaptive.Step(rows,Environment.TickCount64);
                }
                catch(Exception ex) when(last!=null)
                {
                    // Never lower duty on a stale sample or abandon an active
                    // override because monitoring failed. Retry on the next poll.
                    rows=[];
                    (duty,action)=adaptive.FullSpeed(Environment.TickCount64,ex.Message);
                }
                if(!requested || quit.IsCancellationRequested)break;
                if(last==null)
                {
                    guard.Start(watchdogSeconds:settings.WatchdogSeconds);
                    CheckSampleAge(Environment.TickCount64-start);
                }
                if(!requested || quit.IsCancellationRequested)break;
                if (last!=duty)
                {
                    bool Cancelled()
                    {
                        if(!requested || quit.IsCancellationRequested)return true;
                        guard.Beat(settings.WatchdogSeconds);
                        return false;
                    }
                    if(!TrySetDuty(bmc.SetDuty,duty,Cancelled,()=>wake.WaitOne(500),out var failure))
                    {
                        if(failure!=null){commandsFailed=true;reason=failure;}
                        break;
                    }
                    adaptive.Written(Environment.TickCount64);
                    memory?.Save(duty,server:server);
                }
                else guard.Beat(settings.WatchdogSeconds);
                last=duty;
                var sample=new Sample(DateTimeOffset.Now,rows,duty,Action:action,Reason:adaptive.Reason,Server:server);
                stable=SavedDuty.StablePair(previous,sample,settings.PollSeconds);
                previous=sample;
                publish(sample);
                wake.WaitOne(adaptive.Delay(start,Environment.TickCount64));
            }
            cleanExit=quit.IsCancellationRequested && requested && !commandsFailed;
        }
        catch(Exception ex){reason=ex.Message;}
        finally
        {
            if(!requested || commandsFailed)guard.RequestRestore();
            else guard.Dispose();
            if(cleanExit && guard.ReleasedCleanly && stable && previous?.Duty is int confirmed &&
                (DateTimeOffset.Now-previous.At).TotalSeconds>=0 &&
                (DateTimeOffset.Now-previous.At).TotalSeconds<=policy.WatchdogSeconds)
                memory?.Save(confirmed,true,server);
            publish(new(DateTimeOffset.Now,[],null,$"{reason} {guard.Result}"));
        }
    }
    public static Sample Demo(DateTimeOffset at)
    {
        double t=at.ToUnixTimeSeconds()/95d;
        List<Reading> rows=[];
        void Add(string name,int value,string? model=null) => rows.Add(new(name,"°C",Math.Round(value+Math.Sin(t+value)*2+Math.Cos(t/4)*1.4,1),Model:model));
        Add("CPU1 Temp",44,"Intel Xeon Silver 4208"); Add("CPU2 Temp",41,"Intel Xeon Silver 4208");
        for(int i=1;i<=6;i++) Add($"DIMM {i} Temp",30+i,"Micron 8 GB DDR4-2400");
        Add("Ambient Temp",23,"IPMI 0x21");Add("Exhaust Temp",30,"IPMI 0x22");Add("PCH Temp",36,"Intel C620 series chipset");
        Add("GPU 1",39,"NVIDIA Quadro P2200");Add("SSD 9",41,"CT4000P310SSD8");Add("HDD 0",34,"ATA WDC WUH721818AL");Add("HDD 1",37,"ATA OOS22000G");
        for(int i=1;i<=3;i++) rows.Add(new($"Fan {i} Tach","%",Math.Round(10+i*2+Math.Sin(t),1),Model:$"IPMI 0x3{i}"));
        return new(at,rows.ToArray());
    }
}

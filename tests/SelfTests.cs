namespace ThinkSystemFans;

static class SelfTests
{
    public static void Run()
    {
        static void Check(bool ok,string name){if(!ok)throw new Exception(name);}
        Check(Program.NeedsElevation([],false) && !Program.NeedsElevation([],true),"default administrator launch");
        Check(Program.NormalLaunch([]) && Program.NormalLaunch(["--standalone"]) &&
            !Program.NormalLaunch(["--standalone","--read-only"]),"normal launch permits resume");
        foreach(var mode in new[]{"--read-only","--demo","--client","--service","--self-test","--check-sensors"})
            Check(!Program.NormalLaunch([mode]),"unexpected auto start "+mode);
        foreach(var mode in new[]{"--standalone","--demo","--client","--service","--guard","--mock-guard","--check-drives","--check-sensors","--self-test"})
            Check(!Program.NeedsElevation([mode],false),$"unexpected elevation for {mode}");
        var policy=Settings.Default;
        var platform=ServerInfo.Detect("Lenovo","ThinkSystem ST550 -[7X10CTO1WW]-","ThinkSystem",[0,0,10,0x40]);
        var upgraded=ServerInfo.Detect("Lenovo","ThinkSystem ST550","ThinkSystem",[0,0,11,0x05]);
        Check(platform.Supported && platform.Model=="ThinkSystem ST550" && platform.Firmware=="10.40" &&
            upgraded.Supported && upgraded.Firmware=="11.05" &&
            ServerInfo.Detect("Lenovo","ThinkSystem SR650","",[0,0,12,0x31]).Supported &&
            !(platform with{Manufacturer="Other"}).Supported,"dynamic platform and BCD firmware");
        foreach(var (sensor,warm,hot) in new[]{("CPU1 Temp",65,75),("DIMM 2 Temp",70,80),("PCH Temp",65,75),
            ("Ambient Temp",28,35),("Exhaust Temp",45,65),("GPU 1",75,85),("HDD 0",45,55),("SSD 9",60,70)})
        {
            Check(TemperatureDisplay.For(sensor,warm-0.1).Hint.StartsWith("Good") &&
                TemperatureDisplay.For(sensor,warm).Hint.StartsWith("Warm") &&
                TemperatureDisplay.For(sensor,hot-0.1).Hint.StartsWith("Warm") &&
                TemperatureDisplay.For(sensor,hot).Hint.StartsWith("Hot"),sensor+" color boundaries");
        }
        Check(TemperatureDisplay.For("HDD 1",null).Hint.StartsWith("No valid") &&
            TemperatureDisplay.For("Exhaust Temp",55).Hint.StartsWith("Warm") &&
            TemperatureDisplay.For("Drive 8",55).Hint.StartsWith("No temperature") &&
            TemperatureDisplay.For("SSD 9",50).Hint.StartsWith("Good"),"neutral readings and separate drive bands");
        Check(HardwareInventory.CpuName("Intel(R) Xeon(R) Silver 4208 CPU @ 2.10GHz")=="Intel Xeon Silver 4208","CPU model");
        Check(HardwareInventory.MemoryName("Micron Technology",8589934592,26,2400)=="Micron 8 GB DDR4-2400","memory model");
        Check(Extras.Gpu(1,"42, NVIDIA Quadro P2200\r") is {Value:42,Model:"NVIDIA Quadro P2200"} &&
            Extras.Gpu(2,"N/A, NVIDIA GPU") is {Value:null,Model:"NVIDIA GPU"},"GPU model and temperature");
        Check(DriveMonitor.IsVirtual(11,"ThinkSystem M.2 VD","Boot") &&
            DriveMonitor.IsVirtual(11,null,"  thinksystem  M.2 VD ") &&
            new[]{14,15,16}.All(bus=>DriveMonitor.IsVirtual(bus,null,null)),"virtual drive detection");
        Check(!DriveMonitor.IsVirtual(8,"ST16000NM001G","ATA ST16000NM001G") &&
            !DriveMonitor.IsVirtual(11,"Physical SSD","ThinkSystem M.2 VD") &&
            !DriveMonitor.IsVirtual(17,"ThinkSystem M.2 SSD",null) &&
            !DriveMonitor.IsVirtual(0,null,null),"retain physical and unknown disks");
        int[] order=[6,4,5,2,9,1,3,0,8,7];
        var attempts=new int[order.Length];
        var poll=DriveMonitor.Poll(order,id=>{
            Interlocked.Increment(ref attempts[id]);
            var type=id switch {8=>"Drive",9=>"SSD",_=>"HDD"};
            return new($"{type} {id}","°C",id==8?null:30+id);
        });
        Check(attempts.All(n=>n==1) && Reading.Summary(poll,"HDD").Available==8 &&
            Reading.Summary(poll,"HDD").Hottest?.Name=="HDD 7","every disk gets a probe in ST550 enumeration order");
        Reading[] drives=[new("HDD 0","°C",33),new("HDD 1","°C",38),new("HDD 2","°C",null,"Unavailable"),
            new("SSD 3","°C",44),new("Drive 4","°C",48)];
        Check(DriveMonitor.Kind(3)=="HDD" && DriveMonitor.Kind(4)=="SSD" && DriveMonitor.Kind(0)=="Drive","media type");
        Check(Reading.Summary(drives,"HDD")== (drives[1],2,3) &&
            Reading.Summary(drives,"SSD")== (drives[3],1,1),"separate drive maximums");
        Check(Reading.Summary([drives[2]],"HDD")== (null,0,1) &&
            Reading.Summary([],"SSD")== (null,0,0),"unavailable drive temperature");
        byte[] descriptor=new byte[40];
        descriptor[12]=1;descriptor[26]=44;
        Check(DriveMonitor.Decode(descriptor)==44 && DriveMonitor.Decode(descriptor[..39])==null,"temperature descriptor");
        descriptor[26]=0;descriptor[27]=128;
        Check(DriveMonitor.Decode(descriptor)==null,"unknown temperature sentinel");
        byte[] smart=new byte[512];
        smart[2]=194;smart[7]=38;smart[511]=24;
        Check(DriveMonitor.SmartTemperature(smart)==38,"SMART attribute 194");
        smart[7]++;
        Check(DriveMonitor.SmartTemperature(smart)==null,"SMART checksum");
        var cool=Controller.Demo(DateTimeOffset.Now).Sensors.Select(x=>x with{Value=21}).ToArray();
        Check(!DriveMonitor.ShouldMonitor(7,"ATA HDD",null) && !DriveMonitor.ShouldMonitor(7,null,null) &&
            !DriveMonitor.ShouldMonitor(7,"SSD",null) && DriveMonitor.ShouldMonitor(8,"ATA HDD",null) &&
            DriveMonitor.ShouldMonitor(17,"SSD",null),"exclude USB before temperature queries");
        int tries=0;
        var recovered=DriveMonitor.ReadWithRetry(()=>++tries<3?throw new IOException("Device change"):cool,_=>{});
        Check(tries==3 && recovered==cool,"fresh inventory after transient hot-plug errors");
        tries=0;
        var failedInventory=DriveMonitor.ReadWithRetry(()=>{tries++;throw new IOException("Unavailable");},_=>{});
        Check(tries==3 && failedInventory.Single().Error=="Unavailable","persistent drive inventory failure");
        Reject(()=>policy.Check([..cool,..failedInventory]));
        var adaptive=new AdaptiveControl(policy);
        Reading[] At(string name,double value)=>cool.Select(r=>r.Name==name?r with{Value=value}:r).ToArray();
        var normal=At("SSD 9",47);
        Check(adaptive.Step(normal,0).Duty==20,"initial duty");
        for(int sec=10;sec<=300;sec+=10)Check(adaptive.Step(normal,sec*1000).Duty==20,"green SSD stays at minimum");
        Check(new AdaptiveControl(policy with{Minimum=32}).Step(normal,0).Duty==32,"configured starting duty");
        var warmRows=At("HDD 0",45);
        var waiting=new AdaptiveControl(policy with{WaitSeconds=60});
        Check(waiting.Step(warmRows,0).Duty==20,"warm start");
        waiting.Written(3000);
        for(int t=10;t<=60;t+=10)waiting.Step(warmRows,t*1000);
        Check(waiting.Step(warmRows,62000).Duty==20 && waiting.Step(warmRows,63000).Duty==25,"initial wait");
        for(int t=70;t<=120;t+=10)waiting.Step(warmRows,t*1000);
        Check(waiting.Step(warmRows,122999).Duty==25 && waiting.Step(warmRows,123000).Duty==30,"paced increases");
        for(int sec=130;sec<430;sec+=10)Check(waiting.Step(normal,sec*1000).Duty==30,"wait before reduction");
        Check(waiting.Step(normal,430000).Duty==29,"one point reduction");
        Check(waiting.Step(normal,730000).Duty==29,"gap resets timer");
        var hotRows=At("CPU1 Temp",75);
        var now=DateTimeOffset.Now;
        var prior=new Sample(now.AddSeconds(-15),normal,50,Action:"Stable");
        var latest=prior with{At=now.AddSeconds(-5)};
        var stopped=new Sample(now,[],Error:"Stopped. Watchdog stopped. Manual fan duty may persist without supervision.");
        var legacy=SavedDuty.FromHistory([prior,latest,stopped]);
        Check(legacy==new SavedDuty(50,true),"stable history upgrade");
        Check(!SavedDuty.StablePair(prior,latest with{Duty=51}) &&
            !SavedDuty.StablePair(prior,latest with{Action="Hot"}) &&
            !SavedDuty.StablePair(prior,latest with{Action="Waiting"}) &&
            !SavedDuty.StablePair(prior,latest with{At=now.AddSeconds(10)}) &&
            SavedDuty.StablePair(prior with{Action="Minimum"},latest with{Action="Minimum"}),"stable duty criteria");
        Check(SavedDuty.FromHistory([prior,latest])==new SavedDuty(50,false) &&
            SavedDuty.FromHistory([prior,latest,stopped with{Error="XCC restart requested."}])==new SavedDuty(50,false),
            "no auto start after crash or restore");
        var dutyPath=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json");
        try
        {
            DutyMemory Open(SavedDuty? fallback=null)
            {
                var store=new DutyMemory(dutyPath);
                store.Load(fallback);
                return store;
            }
            var empty=Open();
            Check(!empty.CanResume && empty.StartingDuty(policy)==policy.Minimum,"no previous duty");
            var memory=Open(legacy);
            Check(memory.Matches(platform) && !memory.Matches(upgraded),"legacy resume platform");
            Check(memory.CanResume && memory.StartingDuty(policy)==50,"first resume");
            memory.Begin();
            Check(!Open(legacy).CanResume,"resume consumed before control");
            memory.Save(55);
            var savedDuty=Open();
            Check(!savedDuty.CanResume && savedDuty.StartingDuty(policy)==55,"latest command persisted");
            memory.Save(55,true,upgraded);
            var resumed=Open();
            Check(resumed.Matches(upgraded) && !resumed.Matches(platform) &&
                !resumed.Matches(upgraded with{Model="Another model"}),"resume scoped to model and firmware");
            Check(resumed.CanResume && resumed.StartingDuty(policy with{Minimum=60})==60,"resume above floor");
            Check(new AdaptiveControl(policy,resumed.StartingDuty(policy)).Step(normal,0).Duty==55 &&
                new AdaptiveControl(policy,resumed.StartingDuty(policy)).Step(hotRows,0).Duty==100,"resume and Hot override");
            foreach(string invalid in new[]{"broken","{}","{\"Resume\":true}","{\"Duty\":101,\"Resume\":true}"})
            {
                File.WriteAllText(dutyPath,invalid);
                var bad=Open(legacy);
                Check(!bad.CanResume && bad.StartingDuty(policy)==policy.Minimum,"invalid duty fallback");
            }
        }
        finally {File.Delete(dutyPath);File.Delete(dutyPath+".tmp");}
        Check(waiting.Step(hotRows,731000).Duty==100,"hot bypasses delay");
        waiting.Written(732000);
        Check(waiting.Step(hotRows,761999).Duty==100,"hot grace period");
        Check(waiting.Step(hotRows,762000)==(100,"Still Hot") && waiting.Reason!.Contains("CPU1 Temp"),
            "persistent heat warns without stopping control");
        Check(waiting.Step(hotRows,900000).Duty==100 && waiting.Delay(900000,900001)>0,
            "persistent heat maintains full duty without busy polling");
        Check(waiting.Step(normal,910000).Action=="Recovering" && waiting.Reason!.Contains("29%"),"heat warning clears");
        var afterHot=new AdaptiveControl(policy,55);
        afterHot.Step(normal,0);
        afterHot.Step(At("SSD 9",71),10000);
        afterHot.Step(At("SSD 9",73),20000);
        for(int sec=0;sec<=1080;sec+=10)
        {
            var step=afterHot.Step(normal,30000+sec*1000);
            int expected=sec<300?100:sec<780?95-5*((sec-300)/60):sec<1080?55:54;
            Check(step.Duty==expected,$"post-Hot cooling at {sec}s");
            if(sec==780)Check(step.Action=="Recovered","stop exactly at previous duty");
        }
        var interrupted=new AdaptiveControl(policy with{CoolMinutes=1},87);
        interrupted.Step(hotRows,0);
        for(int t=10;t<=70;t+=10)interrupted.Step(normal,t*1000);
        Check(interrupted.Step(At("SSD 9",59),80000).Duty==95,"near Warm pauses accelerated cooling");
        for(int t=90;t<150;t+=10)Check(interrupted.Step(normal,t*1000).Duty==95,"restart cool interval");
        Check(interrupted.Step(normal,150000).Duty==90,"resume after stabilization");
        Check(interrupted.Step(hotRows,160000).Duty==100,"reheat immediately returns to full duty");
        for(int t=170;t<350;t+=10)interrupted.Step(normal,t*1000);
        Check(interrupted.Step(normal,350000)==(87,"Recovered"),"reheat preserves target and clamps last step");
        var floorAfterHot=new AdaptiveControl(policy,55);
        floorAfterHot.Step(hotRows,0);
        floorAfterHot.UpdateSettings(policy with{Minimum=98,CoolMinutes=1});
        for(int t=10;t<70;t+=10)floorAfterHot.Step(normal,t*1000);
        Check(floorAfterHot.Step(normal,70000)==(98,"Recovered"),"raised minimum during recovery");
        var emergency=new AdaptiveControl(policy);
        Check(emergency.Step(hotRows,0).Duty==100,"hot start");
        emergency.Step(normal,20000);
        Check(emergency.Step(hotRows,31000).Duty==100,"hot timer clears");
        var bounded=new AdaptiveControl(policy with{Minimum=98,WaitSeconds=30});
        bounded.Step(warmRows,0);
        bounded.Step(warmRows,10000);
        bounded.Step(warmRows,20000);
        Check(bounded.Step(warmRows,30000).Duty==100,"maximum duty");
        Reject(()=>(policy with{WaitSeconds=0}).Validate());
        var loaded=JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(policy))!;
        loaded.Validate();
        Check(loaded==policy,"adaptive settings round trip");
        var migrated=JsonSerializer.Deserialize<Settings>("""{"Minimum":31,"CoolMinutes":5,"Increase":5,"Margin":3,"Goals":[]}""")!;
        Check(migrated.Minimum==31 && migrated.WaitSeconds==180,"previous settings");
        Check(Settings.Load("""{"Minimum":10,"CoolMinutes":5,"Increase":5,"WaitSeconds":60}""") is
            {Minimum:10,WaitSeconds:180,CoolingMargin:2,WarmSeconds:30},"upgrade old defaults");
        Check(Settings.Load(JsonSerializer.Serialize(policy with{WaitSeconds=60})).WaitSeconds==60,"preserve new custom wait");
        Reject(()=>(policy with{CoolingMargin=-1}).Validate());
        Reject(()=>(policy with{WarmSeconds=301}).Validate());
        var diskPolicy=policy with{Profiles=policy.Profiles with{HDD=new(40,55)},CoolMinutes=1};
        var hold=new AdaptiveControl(diskPolicy,50);
        for(int t=0;t<=200;t+=10)
            Check(hold.Step(At("HDD 0",39),t*1000)==(50,"Stable"),"39 °C holds duty");
        for(int t=210;t<270;t+=10)
            Check(hold.Step(At("HDD 0",38),t*1000).Duty==50,"38 °C starts fresh cool timer");
        Check(hold.Step(At("HDD 0",38),270000).Duty==49,"margin boundary permits reduction");
        var spike=new AdaptiveControl(diskPolicy,45);
        spike.Step(normal,0);
        for(int t=180;t<=210;t+=10)
            Check(spike.Step(At(t%20==0?"HDD 0":"HDD 1",40),t*1000).Duty==45,"separate sensor timers");
        spike.Step(At("HDD 0",39),220000);
        for(int t=230;t<260;t+=10)
            Check(spike.Step(At("HDD 0",40),t*1000).Duty==45,"brief Warm reading");
        Check(spike.Step(At("HDD 0",40),260000).Duty==50,"confirmed Warm reading");
        Check(spike.Step(At("HDD 0",55),261000).Duty==100,"Hot bypasses confirmation");
        var sustained=new AdaptiveControl(diskPolicy);
        for(int t=0;t<180;t+=10)Check(sustained.Step(warmRows,t*1000).Duty==20,"default warm wait");
        Check(sustained.Step(warmRows,180000).Duty==25,"confirmation and wait overlap");
        var gap=new AdaptiveControl(diskPolicy);
        gap.Step(warmRows,0);
        Check(gap.Step(warmRows,180000).Duty==20,"sample gap resets warm confirmation");
        Check(migrated.Profiles==TemperatureBands.Default,"existing settings get default profiles");
        var old=JsonSerializer.Deserialize<Settings>("""{"Minimum":10,"CoolMinutes":5,"Increase":5,"Profiles":{"CPU":{"Warm":65,"Hot":75},"DIMM":{"Warm":70,"Hot":80},"PCH":{"Warm":65,"Hot":75},"Ambient":{"Warm":30,"Hot":40},"Exhaust":{"Warm":45,"Hot":65},"SSD":{"Warm":60,"Hot":70},"HDD":{"Warm":40,"Hot":55}}}""")!;
        old.Validate();
        Check(old.Profiles.GPU==new Band(75,85) && old.Profiles.HDD.Warm==40 && old.PollSeconds==10 &&
            old.WatchdogSeconds==25 && old.HotSeconds==30 && old.Reduction==1 && old.HistoryDays==7,"new defaults on upgrade");
        var tuned=policy with{PollSeconds=30,WatchdogSeconds=50,HotSeconds=12,Reduction=4,CoolMinutes=1,
            HistoryDays=14,Profiles=policy.Profiles with{GPU=new(60,70)}};
        tuned.Validate();
        Check(JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(tuned))==tuned,"timing and profile persistence");
        Reject(()=>(tuned with{WatchdogSeconds=39}).Validate());
        Reject(()=>(tuned with{PollSeconds=0}).Validate());
        Reject(()=>(tuned with{HotSeconds=0}).Validate());
        Reject(()=>(tuned with{Reduction=0}).Validate());
        Reject(()=>(tuned with{HistoryDays=0}).Validate());
        var pace=new AdaptiveControl(tuned,26);
        Check(pace.Step(normal,0).Duty==26 && pace.Delay(0,500)==29500,"poll deadline");
        pace.Step(normal,30000);
        Check(pace.Step(normal,60000).Duty==22,"configured reduction with long polling");
        pace.Step(normal,90000);
        Check(pace.Step(normal,120000).Duty==20,"reduction clamps to minimum");
        Check(pace.Step(At("GPU 1",70),150000).Duty==100,"custom GPU Hot");
        pace.Written(151000);
        Check(pace.Delay(150000,151000)==12000,"Hot check before next normal poll");
        pace.UpdateSettings(tuned with{HotSeconds=10});
        Check(pace.Step(hotRows,161000).Action=="Still Hot","custom warning delay");
        Check(SavedDuty.StablePair(prior,latest with{At=prior.At.AddSeconds(30)},30),"long poll stable pair");
        var folder=Directory.CreateTempSubdirectory("fan-history-");
        try
        {
            var history=new History(folder.FullName){Days=14};
            var older=latest with{At=now.AddDays(-9)};
            history.Append(older);
            history.Append(latest);
            Check(history.Load().Count()==2,"long history retained");
            history.Days=3;
            history.Append(latest);
            Check(history.Load().All(x=>x.At>now.AddDays(-3)) && folder.GetFiles("*.jsonl").Length==1,"shorter retention applied");
        }
        finally {folder.Delete(true);}
        var custom=policy with{Profiles=policy.Profiles with{CPU=new(57,69),SSD=new(50,60),Exhaust=new(22,23)}};
        Check(JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(custom))==custom,"profile persistence");
        Check(custom.Check(At("SSD 9",50)).Warm!=null &&
            TemperatureDisplay.For("SSD 9",50,custom.Profiles).Hint.StartsWith("Warm"),"custom drive profile");
        var revised=new AdaptiveControl(policy);
        revised.Step(normal,0);
        revised.UpdateSettings(custom);
        Check(revised.Step(At("Exhaust Temp",85),10000).Duty==20 &&
            revised.Step(At("CPU1 Temp",69),20000).Duty==100,"live profiles and display-only exhaust");
        Reject(()=>(policy with{Profiles=policy.Profiles with{HDD=new(55,55)}}).Validate());
        Reject(()=>(policy with{Profiles=policy.Profiles with{Ambient=new(0,40)}}).Validate());
        Reject(()=>(policy with{Profiles=policy.Profiles with{CPU=new(40,126)}}).Validate());
        Check(policy.Check(At("HDD 1",46)).Warm!=null && policy.Check(At("SSD 9",46)).Warm==null,"drive bands");
        Check(policy.Check(At("SSD 9",60)).Warm!=null && policy.Check(At("SSD 9",70)).Hot!=null,"SSD boundaries");
        Reject(()=>policy.Check([..cool,drives[2]]));
        Check(adaptive.Step([..cool,new("HDD 8","°C",30)],640000).Action=="Rechecked","healthy drive added");
        Check(adaptive.Step(cool,650000).Action=="Rechecked","drive removed");
        var scanPending=new TaskCompletionSource<Reading[]>();
        int launches=0;
        var scan=new DriveMonitor.ControlScan(()=>++launches==1?scanPending.Task:Task.FromResult(cool));
        Check(scan.Read(0).Single().Name=="Drive telemetry" && scan.Read(0).Single().Value==null && launches==1,
            "bounded wait for storage with no overlapping scans");
        scanPending.SetResult(hotRows);
        Check(scan.Read(0)==cool && launches==2,"discard late drive results");
        Reading[] Outage(Reading[] rows)=>[..rows.Where(r=>Settings.Group(r.Name)!="Drive"),
            new("Drive telemetry","°C",null,"Timed out")];
        var outage=Outage(cool);
        Reject(()=>new AdaptiveControl(policy).Step(outage,0));
        var transient=new AdaptiveControl(policy,61);
        transient.Step(cool,0);
        Check(transient.Step(outage,10000).Duty==61 && transient.Step(cool,20000).Duty==61 &&
            transient.Step(outage,71000).Duty==61,"separate brief outages never accumulate");
        Check(transient.Step(outage,131000).Duty==100,"continuous outage reaches full duty");
        Check(transient.Step(Outage(hotRows),141000).Action=="Hot","Hot during drive fallback");
        Check(transient.Step(Outage(hotRows),171000)==(100,"Still Hot"),"warning during outage");
        var storage=new AdaptiveControl(policy with{CoolMinutes=1},61);
        for(int t=0;t<60000;t+=10000)storage.Step(cool,t);
        Check(storage.Step(outage,60000)==(61,"Sensor retry"),"no reduction when inventory times out");
        Check(storage.Step([..cool,new("HDD 8","°C",null,"unreadable")],119999).Duty==61,
            "partial failure does not reset outage");
        Check(storage.Delay(119999,119999)==1,"schedule drive fallback");
        Check(storage.Step(outage,120000)==(100,"Sensor fallback") &&
            storage.Step(outage,240000).Duty==100,"stay at full duty without recovery");
        for(int t=250000;t<310000;t+=10000)Check(storage.Step(cool,t).Duty==100,"fresh cooling interval");
        Check(storage.Step(cool,310000).Duty==99,"resume gradual reductions");
        var mixed=new AdaptiveControl(policy with{WaitSeconds=10,WarmSeconds=0},61);
        mixed.Step(cool,0);
        Check(mixed.Step(Outage(At("CPU1 Temp",66)),10000).Duty==66,"live Warm sensor during outage");
        Check(mixed.Step(Outage(At("CPU1 Temp",80)),20000).Action=="Hot","Hot overrides drive grace");
        Check(mixed.Step(Outage(At("CPU1 Temp",80)),50000)==(100,"Still Hot"),"Hot during drive retry");
        Check(storage.Step(Outage(At("Fan 1 Tach",0)),320000)==(100,"Check sensors"),"zero tach requests full duty");
        var swap=new AdaptiveControl(policy);
        swap.Step(cool,0);
        Check(swap.Step([..cool,new("SSD 10","°C",70)],10000).Duty==100,"new Hot drive takes priority");
        swap.Step([..cool,new("SSD 10","°C",70),new("HDD 8","°C",37)],20000);
        Check(swap.Step([..cool,new("SSD 10","°C",70)],40000)==(100,"Still Hot"),"new SSD warning");
        Check(policy.Check(At("CPU2 Temp",65)).Warm!=null,"second CPU");
        static void Reject(Action a)
        {
            try{a();}catch(InvalidDataException){return;}
            throw new Exception("Unsafe input accepted");
        }
        var sparse=new HardwareInventory(HardwareInventory.Slots("CPU",["CPU 1"]),
            HardwareInventory.Slots("DIMM",["DIMM 6","DIMM 2"]));
        sparse.VerifySlots(1,2);
        try {sparse.VerifySlots(1,3);throw new Exception("Incomplete slot inventory accepted");}
        catch(IOException){}
        var failed=new Reading("DIMM 7 Temp","°C",null,"Unavailable");
        var filtered=sparse.Installed([..cool,failed]);
        Check(filtered.Where(r=>Settings.Group(r.Name)=="DIMM").Select(r=>r.Name)
            .SequenceEqual(["DIMM 2 Temp","DIMM 6 Temp"]),"non-contiguous installed slots");
        Check(!filtered.Any(r=>r.Name=="CPU2 Temp"),"empty socket");
        Check(policy.Check(filtered).Hot==null,"sparse memory slots");
        var expanded=new HardwareInventory([1,2],[2,6,8,12]);
        expanded.VerifySlots(2,4);
        var upgrade=expanded.Installed([..cool,new("DIMM 8 Temp","°C",34),new("DIMM 12 Temp","°C",70),
            new("Fan 4 Tach","RPM",1500)]);
        Check(policy.Check(upgrade).Warm?.Name=="DIMM 12 Temp","dual socket, four fans, sparse DIMMs");
        Reject(()=>policy.Check(expanded.Installed(upgrade.Where(r=>r.Name!="CPU2 Temp"))));
        Reject(()=>policy.Check(expanded.Installed(upgrade.Where(r=>r.Name!="DIMM 8 Temp"))));
        Reject(()=>policy.Check([..upgrade[..^1],upgrade[^1] with{Value=0}]));
        var withFans=new AdaptiveControl(policy);
        withFans.Step(upgrade,0);
        Check(withFans.Step(upgrade[..^1],10000)==(100,"Check sensors"),"lost fan requests full duty");
        Check(withFans.Step(upgrade[..^1],20000).Duty==100,"lost fan remains supervised");
        Check(HardwareInventory.IsNvidiaGpu(@"PCI\VEN_10DE&DEV_1234",null, [@"PCI\CC_0302"]) &&
            !HardwareInventory.IsNvidiaGpu(@"PCI\VEN_10DE&DEV_1234","MEDIA", [@"PCI\CC_0403"]),"NVIDIA display functions");
        var withoutGpu=cool.Where(r=>Settings.Group(r.Name)!="GPU").ToArray();
        var gpuControl=new AdaptiveControl(policy);
        gpuControl.Step(withoutGpu,0);
        Check(gpuControl.Step([..withoutGpu,..Extras.GpuReadings(2,["37, A","76, B"])],10000).Action=="Waiting",
            "second GPU uses Warm profile");
        Check(gpuControl.Step([..withoutGpu,..Extras.GpuReadings(2,["37, A"])],20000).Action=="Sensor retry","GPU grace");
        Check(gpuControl.Step([..withoutGpu,new("GPU telemetry","°C",null,"Timeout")],80000).Duty==100,"GPU fallback");
        Check(gpuControl.Step(withoutGpu,90000).Action=="Rechecked","GPU removal");
        var broken=sparse.Installed(cool.Where(r=>r.Name!="DIMM 6 Temp")
            .Select(r=>r.Name=="CPU1 Temp"?r with{Value=null,Error="Sensor failed"}:r));
        Check(broken.Single(r=>r.Name=="CPU1 Temp").Error=="Sensor failed" &&
            broken.Single(r=>r.Name=="DIMM 6 Temp").Error!=null,"installed sensor failures remain visible");
        Reject(()=>policy.Check(broken));
        Check(HardwareInventory.Slots("DIMM",["DIMM 1","unknown"])==null &&
            new HardwareInventory(null,null).Installed([failed]).Single()==failed,"unknown inventory");
        using(var reserve=Ipmi.Parameters(32,10,34,[]))
        using(var read=Ipmi.Parameters(32,4,45,[13]))
        {
            Check(reserve["RequestDataSize"].Value is uint size && size==0 && reserve["RequestData"].Value is byte[] {Length:0},"empty CIM request");
            Check(read["RequestData"].Value is byte[] bytes && bytes.SequenceEqual(new byte[]{13})
                && (byte)read["Command"].Value==45 && (byte)read["ResponderAddress"].Value==32,"CIM sensor request");
        }
        Check(Ipmi.ParseReply(null,(byte)0,new byte[]{0,12,34}).SequenceEqual(new byte[]{12,34}),"void WMI response");
        Check(Ipmi.ParseReply(true,0,new byte[]{0}).Length==0,"empty IPMI payload");
        foreach(var bad in new Action[]{
            ()=>Ipmi.ParseReply(false,0,new byte[]{0}),
            ()=>Ipmi.ParseReply(null,193,new byte[]{0}),
            ()=>Ipmi.ParseReply(null,0,new byte[]{1}),
            ()=>Ipmi.ParseReply(null,0,Array.Empty<byte>())})
        {
            try {bad();throw new Exception("Invalid IPMI reply accepted");}
            catch(IOException){}
        }
        Reject(()=>policy.Check(cool.Where(r=>Settings.Group(r.Name)!="CPU").ToArray()));
        Reject(()=>policy.Check(cool.Where(r=>Settings.Group(r.Name)!="DIMM").ToArray()));
        Reject(()=>policy.Check(cool.Where(r=>r.Unit=="°C").ToArray()));
        Reject(()=>policy.Check([..cool,cool[^1]]));
        Check(policy.Check(filtered.Where(r=>r.Name!="Fan 2 Tach").ToArray()).Hot==null,"two nonconsecutive fans");
        var exhaust=new AdaptiveControl(policy);
        var absent=cool.Where(r=>r.Name!="Exhaust Temp").ToArray();
        Check(exhaust.Step(absent,0).Duty==policy.Minimum &&
            exhaust.Step(At("Exhaust Temp",42),10000).Duty==policy.Minimum &&
            exhaust.Step(At("Exhaust Temp",90),20000).Duty==policy.Minimum &&
            exhaust.Step([..absent,new("Exhaust Temp","°C",null,"Unavailable")],30000).Duty==policy.Minimum &&
            exhaust.Step(absent,40000).Duty==policy.Minimum,"exhaust is telemetry only");
        Check(new AdaptiveControl(policy).Step([..cool,new("Drive 8","°C",48)],0).Duty==100,"unknown drive Hot");
        var retryBoard=new AdaptiveControl(policy,42);
        retryBoard.Step(cool,0);
        Reading[] missingCpu=[cool[0] with{Value=null,Error="Failed"},..cool[1..]];
        Check(retryBoard.Step(missingCpu,10000)==(42,"Sensor retry"),"hold on single missing CPU");
        Check(retryBoard.Step(missingCpu,15000).Duty==100,"full duty on repeated missing CPU");
        Check(retryBoard.Step(cool,20000).Action=="Stable","automatic sensor recovery");
        Reject(()=>policy.Check([cool[0] with{Value=0},..cool[1..]]));
        Reject(()=>policy.Check([..cool[..^1],cool[^1] with{Value=null}]));
        var live=new AdaptiveControl(policy);
        live.Step(normal,0);
        live.UpdateSettings(new(40,60,100,600));
        Check(live.Step(warmRows,10000).Duty==40,"raised minimum during control");
        live.UpdateSettings(new(0,1,1,10){WarmSeconds=0});
        Check(live.Step(warmRows,20000).Duty==41,"updated wait and step without dropping duty");
        Check(live.Step(hotRows,30000).Duty==100,"hot overrides live settings");
        live.UpdateSettings(new(100,60,100,600));
        Check(live.Step(hotRows,60000)==(100,"Still Hot"),"warning after settings change");
        Check(new AdaptiveControl(new(0,1,1,10)).Step(normal,0).Duty==0,"zero minimum");
        Reject(()=>(policy with{Minimum=-1}).Validate());
        Reject(()=>(policy with{Minimum=101}).Validate());
        Reject(()=>(policy with{Increase=0}).Validate());
        Reject(()=>(policy with{Increase=101}).Validate());
        Reject(()=>(policy with{WaitSeconds=601}).Validate());
        Reject(()=>(policy with{CoolMinutes=61}).Validate());
        Reject(()=>(policy with{CoolMinutes=0}).Validate());
        byte[] r=new byte[50];r[24]=10;r[29]=240;
        Check(Ipmi.Decode(r,31)==31,"decode");
        r[20]=128;Check(Ipmi.Decode(r,255)==-1,"signed reading");
        Controller.CheckSampleAge(18000);
        Reject(()=>Controller.CheckSampleAge(18001));
        int writes=0;
        void FailTwice(int duty){if(++writes<3)throw new IOException("IPMI busy");}
        Check(Controller.TrySetDuty(FailTwice,100,()=>false,()=>{},out var failure) && writes==3 && failure==null,
            "third command succeeds without restart");
        writes=0;
        Check(!Controller.TrySetDuty(_=>{writes++;throw new IOException("IPMI busy");},100,()=>false,()=>{},out failure)
            && writes==3 && failure!=null,"three consecutive failures request restore");
        writes=0;
        Check(!Controller.TrySetDuty(FailTwice,100,()=>writes>0,()=>{},out failure)
            && writes==1 && failure==null,"exit during retries does not request restore");
        using(var guard=new Watchdog())
        {
            guard.Start(true,180);
            guard.Beat(15);
            Check(guard.WaitForTest(),"Watchdog timeout");
        }
        var stop=new Watchdog();
        stop.Start(true);
        stop.RequestRestore();
        Check(stop.Result.StartsWith("XCC restart requested"),"Watchdog stop");
        var exit=new Watchdog();
        exit.Start(true);
        exit.Beat();
        exit.Dispose();
        Check(exit.ReleasedCleanly && exit.Result.StartsWith("Watchdog stopped.") && !stop.ReleasedCleanly,"Exit leaves fan duty untouched");
        new Dashboard(true,false,true).SmokeTest();
    }
}

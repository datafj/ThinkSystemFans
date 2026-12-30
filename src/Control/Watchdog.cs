using System.IO.MemoryMappedFiles;

namespace ThinkSystemFans;

sealed class Watchdog : IDisposable
{
    readonly string token="TSFan"+Guid.NewGuid().ToString("N");
    readonly MemoryMappedFile timeout;
    readonly MemoryMappedViewAccessor seconds;
    readonly EventWaitHandle pulse,ready,stop,armed,leaveManual;
    const int Released=3;
    Process? process;
    bool active;
    bool simulation;
    public string Result {get;private set;}="No override sent.";
    public bool ReleasedCleanly {get;private set;}
    public Watchdog()
    {
        timeout=MemoryMappedFile.CreateNew(token+"timeout",sizeof(int));
        seconds=timeout.CreateViewAccessor();
        pulse=new(false,EventResetMode.AutoReset,token+"pulse");
        ready=new(false,EventResetMode.ManualReset,token+"ready");
        stop=new(false,EventResetMode.ManualReset,token+"stop");
        armed=new(false,EventResetMode.ManualReset,token+"armed");
        leaveManual=new(false,EventResetMode.ManualReset,token+"leaveManual");
    }

    public void Start(bool test=false,int watchdogSeconds=25)
    {
        simulation=test;
        seconds.Write(0,watchdogSeconds);
        process=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,
            $"{(test?"--mock-guard":"--guard")} {token} {Environment.ProcessId}"){UseShellExecute=false,CreateNoWindow=true});
        if (!ready.WaitOne(10000)) throw new IOException("Watchdog failed to start");
        active=true;
        armed.Set();
        Beat();
    }
    public void Beat(int? watchdogSeconds=null)
    {
        if (process!.HasExited || stop.WaitOne(0)) throw new IOException("Lost watchdog. Check XCC immediately.");
        if(watchdogSeconds is int value)seconds.Write(0,value);
        pulse.Set();
    }
    // Never turn ordinary cleanup or an exception into a restart request.
    public void Dispose()=>Finish(true);
    public void RequestRestore()=>Finish(false);
    void Finish(bool exiting)
    {
        bool lost=active && process!.HasExited && !stop.WaitOne(0);
        if(exiting && active)
        {
            // Keep the owner alive until the watchdog acknowledges the deliberate exit.
            leaveManual.Set();
            process!.WaitForExit();
            ReleasedCleanly=process.ExitCode==Released;
            Result=process.ExitCode switch
            {
                Released=>"Watchdog stopped. Manual fan duty may persist without supervision.",
                0=>"XCC restart requested before exit. Verify cooling.",
                _=>"Watchdog exit unconfirmed. Verify cooling immediately."
            };
        }
        else stop.Set();
        if (active && !exiting)
        {
            Result="XCC restart unconfirmed. Verify cooling immediately.";
            if (process!.WaitForExit(12000) && process.ExitCode==0)
                Result="XCC restart requested. Verify automatic fan response manually.";
            else if(lost && !simulation)
            {
                // Only take over if the guard died before signalling recovery.
                try
                {
                    using var fallback=new Ipmi();
                    fallback.Restart();
                    Result="Backup XCC restart requested. Verify automatic fan response manually.";
                }
                catch { Result="Watchdog lost. XCC restart unconfirmed. Verify cooling immediately."; }
            }
        }
        process?.Dispose();
        seconds.Dispose();timeout.Dispose();
        pulse.Dispose(); ready.Dispose(); stop.Dispose(); armed.Dispose(); leaveManual.Dispose();
    }
    public static int Run(string token,int pid,bool test)
    {
        try
        {
            if (!token.StartsWith("TSFan") || !Guid.TryParseExact(token[5..],"N",out _)) return 1;
            using var timeout=MemoryMappedFile.OpenExisting(token+"timeout",MemoryMappedFileRights.Read);
            using var seconds=timeout.CreateViewAccessor(0,sizeof(int),MemoryMappedFileAccess.Read);
            using var owner=Process.GetProcessById(pid);
            using var pulse=EventWaitHandle.OpenExisting(token+"pulse");
            using var ready=EventWaitHandle.OpenExisting(token+"ready");
            using var stop=EventWaitHandle.OpenExisting(token+"stop");
            using var armed=EventWaitHandle.OpenExisting(token+"armed");
            using var leaveManual=EventWaitHandle.OpenExisting(token+"leaveManual");
            using var bmc=test?null:new Ipmi();
            bmc?.Verify();
            ready.Set();
            if (WaitHandle.WaitAny([armed,stop],15000)!=0) return 1;
            var timer=Stopwatch.StartNew();
            WaitHandle[] signals=[stop,leaveManual,pulse];
            long TimeoutMs()=>Math.Clamp(seconds.ReadInt32(0),15,180)*(test?20L:1000L);
            long limit=TimeoutMs();
            while (!owner.HasExited && timer.ElapsedMilliseconds<limit)
            {
                int signal=WaitHandle.WaitAny(signals,100);
                if(signal==0)break;
                if(signal==1)return Released;
                if(signal==2){limit=TimeoutMs();timer.Restart();}
            }
            stop.Set();
            bmc?.Restart();
            return 0;
        }
        catch {return 2;}
    }
    public bool WaitForTest() => process!.WaitForExit(5000) && process.ExitCode==0;
}

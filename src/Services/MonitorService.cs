using System.IO.Pipes;
using System.ServiceProcess;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ThinkSystemFans;

// The service exposes a one-way telemetry stream. It accepts no control messages.
sealed class MonitorService : ServiceBase
{
    const string Pipe="ThinkSystemFans.v1";
    readonly CancellationTokenSource quit=new();
    readonly History history=new(Path.Combine(AppContext.BaseDirectory,"History"));
    volatile Sample latest=new(DateTimeOffset.Now,[],null,"Discovering sensors…");
    Controller? worker;
    public MonitorService() {ServiceName="ThinkSystemFans"; CanShutdown=true;}
    public static async Task StopClientService()
    {
        using var service=new ServiceController("ThinkSystemFans");
        if(service.Status==ServiceControllerStatus.Stopped)return;
        if(service.Status!=ServiceControllerStatus.StopPending)
        {
            using var stop=Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"sc.exe"),"stop ThinkSystemFans")
                {UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden});
            if(stop==null)throw new IOException("Unable to start service control.");
            await stop.WaitForExitAsync();
            if(stop.ExitCode!=0)throw new IOException($"Service control returned {stop.ExitCode}.");
        }
        await Task.Run(()=>service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(15)));
    }
    protected override void OnStart(string[] args)
    {
        worker=new(false,false,s=>{latest=s;history.Append(s);});
        var config=Path.Combine(AppContext.BaseDirectory,"monitor.json");
        if(File.Exists(config))
        {
            var options=JsonSerializer.Deserialize<MonitorOptions>(File.ReadAllText(config))??new();
            var defaults=Settings.Default;
            var settings=defaults with{PollSeconds=options.PollSeconds??defaults.PollSeconds,
                WatchdogSeconds=options.WatchdogSeconds??defaults.WatchdogSeconds,
                HistoryDays=options.HistoryDays??defaults.HistoryDays};
            worker.UpdateSettings(settings);
            history.Days=settings.HistoryDays;
        }
        Task.Run(worker.Run);
        Task.Run(Serve);
    }
    sealed record MonitorOptions(int? PollSeconds=null,int? WatchdogSeconds=null,int? HistoryDays=null);
    async Task Serve()
    {
        var acl=new PipeSecurity();
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),PipeAccessRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.InteractiveSid,null),PipeAccessRights.Read,AccessControlType.Allow));
        while(!quit.IsCancellationRequested)
        {
            try
            {
                using var pipe=NamedPipeServerStreamAcl.Create(Pipe,PipeDirection.Out,1,PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,0,65536,acl);
                await pipe.WaitForConnectionAsync(quit.Token);
                using var timeout=new CancellationTokenSource(2000);
                await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(latest),timeout.Token);
            }
            catch(Exception) when (!quit.IsCancellationRequested) {await Task.Delay(500);}
        }
    }
    public static Sample Fetch()
    {
        using var pipe=new NamedPipeClientStream(".",Pipe,PipeDirection.In,PipeOptions.Asynchronous,TokenImpersonationLevel.Anonymous);
        pipe.Connect(2500);
        using var timeout=new CancellationTokenSource(3000);
        using var stream=new MemoryStream();
        byte[] buf=new byte[8192];
        int count;
        while((count=pipe.ReadAsync(buf.AsMemory(),timeout.Token).AsTask().GetAwaiter().GetResult())>0)
        {
            if (stream.Length+count>256000) throw new IOException("Oversize sample");
            stream.Write(buf,0,count);
        }
        return JsonSerializer.Deserialize<Sample>(stream.ToArray())??throw new IOException("Empty sample");
    }
    protected override void OnStop(){quit.Cancel();worker?.Stop();}
    protected override void OnShutdown()=>OnStop();
}

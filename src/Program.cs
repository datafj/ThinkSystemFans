using System.ServiceProcess;

namespace ThinkSystemFans;

static class Program
{
    internal static bool LaunchElevated(bool resume=true)
    {
        // The explicit argument prevents another UAC prompt if elevation was ineffective.
        using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath!, resume?"--standalone":"--standalone --read-only")
            {UseShellExecute=true,Verb="runas",WorkingDirectory=AppContext.BaseDirectory});
        return child!=null;
    }

    internal static bool NeedsElevation(string[] args,bool elevated)=>args.Length==0 && !elevated;

    [STAThread]
    static int Main(string[] args)
    {
        if(NeedsElevation(args,Controller.Elevated))
        {
            try {if(LaunchElevated())return 0;}
            catch(System.ComponentModel.Win32Exception ex)
            {
                // Cancellation leaves the standard read-only dashboard available.
                if(ex.NativeErrorCode!=1223)
                    System.Windows.MessageBox.Show(ex.Message,"Unable to start as administrator");
            }
        }
        if(args is ["--guard" or "--mock-guard",var token,var id] && int.TryParse(id,out int pid))
            return Watchdog.Run(token,pid,args[0]=="--mock-guard");
        if(args is ["--service"]) {ServiceBase.Run(new MonitorService());return 0;}
        if(args is ["--check-drives" or "--check-sensors" or "--self-test"])Directory.CreateDirectory("artifacts");
        if(args is ["--check-drives"])
        {
            var drives=DriveMonitor.Read();
            File.WriteAllText("artifacts/drives.json",JsonSerializer.Serialize(drives,new JsonSerializerOptions{WriteIndented=true}));
            return drives.Any(Settings.Valid)?0:1;
        }
        if(args is ["--check-sensors"])
        {
            Sample sample;
            try
            {
                using var ipmi=new Ipmi();
                sample=new(DateTimeOffset.Now,ipmi.ReadAll());
            }
            catch(Exception ex){sample=new(DateTimeOffset.Now,[],null,ex.Message);}
            File.WriteAllText("artifacts/sensors.json",JsonSerializer.Serialize(sample,new JsonSerializerOptions{WriteIndented=true}));
            return sample.Sensors.Any(Settings.Valid)?0:1;
        }
        var app=new System.Windows.Application();
        if(args is ["--self-test"])
        {
            try
            {
                SelfTests.Run();
                File.WriteAllText("artifacts/test-result.txt","Passed drive, inventory, adaptive, sensor, ramp, watchdog and dashboard tests.");
                return 0;
            }
            catch(Exception ex){File.WriteAllText("artifacts/test-result.txt",ex.ToString());return 1;}
        }
        return app.Run(new Dashboard(args.Contains("--demo"),args.Contains("--client"),resume:NormalLaunch(args)));
    }
    internal static bool NormalLaunch(string[] args)=>args is [] or ["--standalone"];
}

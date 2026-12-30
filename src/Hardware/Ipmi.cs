using Microsoft.Management.Infrastructure;
using Microsoft.Management.Infrastructure.Options;
using CimType=Microsoft.Management.Infrastructure.CimType;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;

namespace ThinkSystemFans;

sealed record ServerInfo(string Manufacturer,string Model,string Firmware)
{
    internal bool Supported=>Manufacturer.Equals("Lenovo",StringComparison.OrdinalIgnoreCase) &&
        Model.Length>0 && Firmware.Length>0;
    internal string Caption=>$"{Manufacturer.ToUpperInvariant()}  /  {Model}  ·  XCC {Firmware}";

    internal static ServerInfo Detect(string manufacturer,string model,string family,byte[] id)
    {
        if(id.Length<4 || (id[2]&128)!=0 || (id[3]&15)>9 || (id[3]>>4)>9)
            throw new IOException("Controller firmware revision unavailable.");
        string name=Regex.Replace(model.Trim(),@"\s*-?\[.*$","").Trim();
        if(name=="")name=family.Trim();
        return new(manufacturer.Trim(),name,$"{id[2]}.{id[3]:X2}");
    }
}

sealed class Ipmi : IDisposable
{
    const string Namespace="root/wmi";
    readonly CimSession session=CimSession.Create(null);
    readonly CimInstance device;
    readonly byte address;
    readonly List<(string Name,string Unit,byte[] Record)> sensors = [];
    readonly Lazy<HardwareInventory> hardware=new(HardwareInventory.Discover);

    public Ipmi()
    {
        try
        {
            var rows=session.QueryInstances(Namespace,"WQL","SELECT * FROM Microsoft_IPMI WHERE Active=TRUE").ToArray();
            if(rows.Length!=1)
            {
                foreach(var row in rows) row.Dispose();
                throw new IOException($"Expected one active Windows IPMI provider, found {rows.Length}.");
            }
            device=rows[0];
            address=Convert.ToByte(device.CimInstanceProperties["BMCAddress"]?.Value
                ?? throw new IOException("Missing BMCAddress."));
        }
        catch(Exception ex)
        {
            device?.Dispose();
            session.Dispose();
            throw Failure("opening root/wmi Microsoft_IPMI",ex);
        }
    }
    public void Dispose() {device.Dispose();session.Dispose();}

    static IOException Failure(string step,Exception ex)
    {
        if(ex is UnauthorizedAccessException or CimException {NativeErrorCode:NativeErrorCode.AccessDenied} || ex.HResult==unchecked((int)0x80070005))
            return new IOException("Windows denied IPMI access. Run as administrator or connect to the monitoring service.",ex);
        return new IOException($"Error {step} (0x{ex.HResult:X8}): {ex.Message.Trim()}",ex);
    }

    internal static CimMethodParametersCollection Parameters(byte address,byte net,byte command,byte[] data) => new()
    {
        CimMethodParameter.Create("NetworkFunction",net,CimType.UInt8,CimFlags.In),
        CimMethodParameter.Create("Command",command,CimType.UInt8,CimFlags.In),
        CimMethodParameter.Create("Lun",(byte)0,CimType.UInt8,CimFlags.In),
        CimMethodParameter.Create("ResponderAddress",address,CimType.UInt8,CimFlags.In),
        CimMethodParameter.Create("RequestData",data,CimType.UInt8Array,CimFlags.In),
        CimMethodParameter.Create("RequestDataSize",(uint)data.Length,CimType.UInt32,CimFlags.In)
    };

    byte[] Request(byte net,byte command,params byte[] data)
    {
        try
        {
            using var input=Parameters(address,net,command,data);
            using var options=new CimOperationOptions{Timeout=TimeSpan.FromSeconds(5)};
            using var output=session.InvokeMethod(Namespace,device,"RequestResponse",input,options);
            var result=output.ReturnValue?.Value;
            return ParseReply(result==null?null:Convert.ToBoolean(result),output.OutParameters["CompletionCode"]?.Value,
                output.OutParameters["ResponseData"]?.Value);
        }
        catch(Exception ex) {throw Failure($"sending IPMI {net}/{command}",ex);}
    }
    internal static byte[] ParseReply(bool? success,object? code,object? data)
    {
        if(success==false || code==null || Convert.ToInt32(code)!=0)
            throw new IOException($"IPMI completion code {code??"missing"}");
        if(data is not byte[] packet || packet.Length==0 || packet[0]!=0)
            throw new IOException("Invalid Microsoft_IPMI response packet.");
        return packet[1..];
    }

    ServerInfo? server;
    public ServerInfo? Identify()
    {
        if(server!=null)return server;
        try {return ReadServer(false);}
        catch(Exception){return null;} // Monitoring can continue without model metadata.
    }
    public ServerInfo Verify()=>ReadServer(true);
    ServerInfo ReadServer(bool verify)
    {
        var id=Request(6,1);
        using var query=new ManagementObjectSearcher("SELECT * FROM Win32_ComputerSystem");
        using var rows=query.Get();
        using var pc=rows.Cast<ManagementObject>().Single();
        server=ServerInfo.Detect($"{pc["Manufacturer"]}",$"{pc["Model"]}",$"{pc["SystemFamily"]}",id);
        if(!verify)return server;
        if(!server.Supported)throw new IOException("Control requires an identified Lenovo server and firmware revision.");
        using var memory=new ManagementObjectSearcher("SELECT Capacity FROM Win32_PhysicalMemory");
        using var modules=memory.Get();
        hardware.Value.VerifySlots(Convert.ToInt32(pc["NumberOfProcessors"]),modules.Count);
        return server;
    }
    public void SetDuty(int duty)
    {
        if (duty is <0 or >100) throw new ArgumentOutOfRangeException(nameof(duty));
        Request(58,7,255,(byte)duty,1);
    }
    public void Restart() => Request(6,2);

    public static double Decode(byte[] r,int raw)
    {
        static int Signed(int n,int bits) => n >= 1<<(bits-1) ? n-(1<<bits) : n;
        if (r[23]!=0) throw new IOException("Nonlinear sensor");
        raw=(r[20]>>6) switch {0=>raw,1=>raw>=128?raw-255:raw,2=>Signed(raw,8),_=>throw new IOException("Non-analog sensor")};
        int m=Signed(r[24]+((r[25]&192)<<2),10), b=Signed(r[26]+((r[27]&192)<<2),10);
        return Math.Round((m*raw+b*Math.Pow(10,Signed(r[29]&15,4)))*Math.Pow(10,Signed(r[29]>>4,4)),2);
    }

    void Discover()
    {
        var res=Request(10,34);
        if (res.Length!=2) throw new IOException("Invalid SDR reservation");
        int id=0,next=0;
        for (int i=0;i<1024;i++,id=next)
        {
            byte[] r=[];
            int size=5;
            while (r.Length<size)
            {
                int take=Math.Min(16,size-r.Length);
                var p=Request(10,35,res[0],res[1],(byte)id,(byte)(id>>8),checked((byte)r.Length),(byte)take);
                if (p.Length!=take+2) throw new IOException("Incomplete SDR record");
                next=p[0]+256*p[1];
                r=[..r,..p[2..]];
                if (r[3]!=1) break;
                size=5+r[4];
            }
            if (r.Length>48 && r[5]==address && (r[6]&3)==0 && (r[47]>>6)==3 &&
                (r[21]==1 || (r[12]==4 && r[21] is 18 or 19)))
            {
                int len=r[47]&31;
                if (len>0 && 48+len<=r.Length)
                {
                    var name=Regex.Replace(Encoding.ASCII.GetString(r,48,len).Trim('\0',' '),@"\s+"," ");
                    name=Regex.Replace(name,@"^CPU\s*(\d+) Temp$","CPU$1 Temp",RegexOptions.IgnoreCase);
                    name=Regex.Replace(name,@"^DIMM\s*(\d+) Temp$","DIMM $1 Temp",RegexOptions.IgnoreCase);
                    sensors.Add((name,r[21] switch{1=>"°C",18=>"RPM",_=>"%"},r));
                }
            }
            if (next==65535)
            {
                if (sensors.Count==0) throw new IOException("No supported IPMI sensors.");
                return;
            }
        }
        throw new IOException("SDR traversal limit");
    }

    public Reading[] ReadAll(Func<Reading[]>? readDrives=null)
    {
        if (sensors.Count==0) Discover();
        List<Reading> rows=[];
        foreach (var (name,unit,r) in sensors)
        {
            if(!hardware.Value.Includes(name))continue;
            var sensorId=$"IPMI 0x{r[7]:X2}";
            try
            {
                var p=Request(4,45,r[7]);
                if (p.Length<2 || (p[1]&96)!=64) throw new IOException("Unavailable or scanning disabled");
                rows.Add(new(name,unit,Decode(r,p[0]),Model:sensorId));
            }
            catch(Exception ex) { rows.Add(new(name,unit,null,ex.Message,sensorId)); }
        }
        rows.AddRange(Extras.Read());
        rows.AddRange(readDrives==null?DriveMonitor.Read():readDrives());
        return hardware.Value.Installed(rows);
    }
}

static class Extras
{
    internal static Reading Gpu(int index,string line)
    {
        var fields=line.Split(',',2,StringSplitOptions.TrimEntries);
        string? model=fields.Length==2?fields[1].Trim('"'):null;
        return int.TryParse(fields[0],out int temp)
            ?new($"GPU {index}","°C",temp,Model:model)
            :new($"GPU {index}","°C",null,"NVIDIA temperature unavailable",model);
    }

    internal static IEnumerable<Reading> GpuReadings(int expected,string[] lines)
    {
        for(int i=0;i<lines.Length;i++)yield return Gpu(i+1,lines[i]);
        if(lines.Length!=expected)
            yield return new("GPU telemetry","°C",null,$"Windows detected {expected} NVIDIA GPUs but nvidia-smi reported {lines.Length}.");
    }

    public static Reading[] Read()
    {
        List<Reading> rows=[];
        try
        {
            int expected=HardwareInventory.NvidiaCount();
            if(expected>0)
            {
                string path=Path.Combine(Environment.SystemDirectory,"nvidia-smi.exe");
                if(!File.Exists(path))throw new IOException("NVIDIA GPU detected but nvidia-smi is missing.");
                using var process=Process.Start(new ProcessStartInfo(path,"--query-gpu=temperature.gpu,name --format=csv,noheader,nounits")
                    {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true})!;
                var output=process.StandardOutput.ReadToEndAsync();
                if (!process.WaitForExit(3000)) {process.Kill(); throw new IOException("GPU timeout");}
                var lines=output.Result.Split('\n',StringSplitOptions.RemoveEmptyEntries);
                if (process.ExitCode!=0 || lines.Length==0) throw new IOException("NVIDIA temperature unavailable");
                rows.AddRange(GpuReadings(expected,lines));
            }
        }
        catch(Exception ex){rows.Add(new("GPU telemetry","°C",null,ex.Message));}
        return rows.ToArray();
    }
}

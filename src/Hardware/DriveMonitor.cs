using Microsoft.Management.Infrastructure;
using Microsoft.Management.Infrastructure.Options;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace ThinkSystemFans;

static class DriveMonitor
{
    const string Storage=@"root/Microsoft/Windows/Storage";
    static object? Field(CimInstance disk,string name)=>disk.CimInstanceProperties[name]?.Value;

    internal static string Kind(int media) => media switch {3=>"HDD",4=>"SSD",_=>"Drive"};

    internal static bool IsVirtual(int bus,string? model,string? friendlyName)
    {
        // Virtual, File Backed Virtual and Storage Spaces. RAID also exposes real disks.
        if(bus is 14 or 15 or 16)return true;
        // The Lenovo M.2 controller presents its logical volume as a SATA disk.
        var identity=string.IsNullOrWhiteSpace(model)?friendlyName:model;
        return Regex.IsMatch(identity?.Trim()??"", @"^(?:Lenovo\s+)?ThinkSystem\s+M\.2\s+VD$",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    }

    public static Reading[] Read()=>ReadWithRetry(ReadOnce,Thread.Sleep);

    // The control loop must not wait on a hung Windows storage provider. Keep only
    // one scan in flight and discard results that missed their original sample.
    internal sealed class ControlScan(Func<Task<Reading[]>> start)
    {
        Task<Reading[]>? pending;

        internal Reading[] Read(int budgetMs)
        {
            if(pending is not {IsCompleted:false})
            {
                if(pending is {IsFaulted:true})_ = pending.Exception;
                try
                {
                    pending=start();
                    if(pending.Wait(budgetMs))return pending.Result;
                }
                catch(Exception ex)
                {
                    return [new("Drive telemetry","°C",null,ex.GetBaseException().Message)];
                }
            }
            return [new("Drive telemetry","°C",null,"Storage query timed out")];
        }
    }

    internal static bool ShouldMonitor(int bus,string? model,string? friendlyName) =>
        bus!=7 && !IsVirtual(bus,model,friendlyName);

    // Windows can temporarily fail the whole storage query during hot-plug.
    // Retry a fresh inventory, never substitute stale temperatures or reset the watchdog.
    internal static Reading[] ReadWithRetry(Func<Reading[]> read,Action<int> wait)
    {
        long start=Environment.TickCount64;
        for(int attempt=0;;attempt++)
        {
            try {return read();}
            catch(Exception ex)
            {
                if(attempt>=2 || Environment.TickCount64-start>=4000)
                    return [new("Drive telemetry","°C",null,ex.GetBaseException().Message.Trim())];
                wait(attempt==0?350:900);
            }
        }
    }

    static Reading[] ReadOnce()
    {
        List<CimInstance> disks=[];
        try
        {
            bool elevated=Controller.Elevated;
            using var session=CimSession.Create(null);
            using var timeout=new CimOperationOptions{Timeout=TimeSpan.FromSeconds(3)};
            var numbers=new Dictionary<uint,string>();
            // Apply the same Windows BusTypeUsb filter to both halves of the identity match.
            const string filter="BusType <> 7 OR BusType IS NULL";
            foreach(var d in session.QueryInstances(Storage,"WQL","SELECT * FROM MSFT_Disk WHERE "+filter,timeout))
                using(d)
                    if(Field(d,"Number") is uint number && Field(d,"UniqueId") is string uid && !string.IsNullOrWhiteSpace(uid))
                        numbers[number]=uid.Trim();
            disks.AddRange(session.QueryInstances(Storage,"WQL","SELECT * FROM MSFT_PhysicalDisk WHERE "+filter,timeout));
            if(disks.Count==0)throw new IOException("No non-USB drives reported by Windows.");
            var physical=disks.Where(d=>ShouldMonitor(Convert.ToInt32(Field(d,"BusType")),
                Field(d,"Model")?.ToString(),Field(d,"FriendlyName")?.ToString())).ToArray();
            return Poll(physical,disk=>ReadDisk(disk,numbers,elevated));
        }
        finally {foreach(var disk in disks)disk.Dispose();}
    }

    // Limit concurrent I/O, not which disks are eligible for a reading.
    internal static Reading[] Poll<T>(IReadOnlyList<T> disks,Func<T,Reading> read)
    {
        var rows=new Reading[disks.Count];
        Parallel.For(0,rows.Length,new ParallelOptions{MaxDegreeOfParallelism=3},i=>rows[i]=read(disks[i]));
        return rows.OrderBy(r=>r.Name.Split(' ')[0]).ThenBy(r=>r.Name.Length).ThenBy(r=>r.Name).ToArray();
    }

    static Reading ReadDisk(CimInstance disk,Dictionary<uint,string> numbers,bool elevated)
    {
        var id=Field(disk,"DeviceId")?.ToString();
        var model=Field(disk,"FriendlyName")?.ToString()?.Trim();
        var kind=Kind(Convert.ToInt32(Field(disk,"MediaType")));
        var name=$"{kind} {id}";
        // Only address PhysicalDriveN directly when both identity and number match.
        bool matched=uint.TryParse(id,out var n) && numbers.TryGetValue(n,out var uid) &&
            uid.Equals(Field(disk,"UniqueId")?.ToString()?.Trim(),StringComparison.OrdinalIgnoreCase);
        bool ata=matched && kind=="HDD" && model?.StartsWith("ATA ",StringComparison.OrdinalIgnoreCase)==true;
        double? value=null;
        string? error=null;
        try
        {
            if(matched)value=QueryTemperature(n);
            if(value==null && elevated && ata)value=ReadSmartTemperature(n);
            if(value==null && elevated)
            {
                using var session=CimSession.Create(null);
                using var timeout=new CimOperationOptions{Timeout=TimeSpan.FromSeconds(3)};
                using var input=new CimMethodParametersCollection
                {
                    CimMethodParameter.Create("PhysicalDisk",disk,CimType.Instance,CimFlags.In)
                };
                using var result=session.InvokeMethod(Storage,"PS_StorageCmdlets","GetStorageReliabilityCounter",input,timeout);
                if(result.OutParameters["StorageReliabilityCounter"]?.Value is CimInstance counter)
                {
                    var temp=Convert.ToDouble(Field(counter,"Temperature"));
                    if(temp is >0 and <=125)value=temp;
                }
            }
        }
        catch(Exception ex){error=ex.Message.Trim();}
        error??=!elevated?"Administrator access required for additional temperature checks":
            ata?"No temperature from SMART or Windows reliability counters":"Windows did not report a temperature";
        return new(name,"°C",value,value==null?error:null,model);
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DeviceIoControl(SafeFileHandle handle,uint code,byte[] query,int size,
        [Out] byte[] output,int capacity,out int used,IntPtr overlapped);

    static double? QueryTemperature(uint number)
    {
        using var handle=CreateFile($@"\\.\PhysicalDrive{number}",0,3,IntPtr.Zero,3,0,IntPtr.Zero);
        if(handle.IsInvalid)return null;
        byte[] query=new byte[12],output=new byte[4096];
        query[0]=52; // StorageDeviceTemperatureProperty, PropertyStandardQuery
        return DeviceIoControl(handle,0x2D1400,query,query.Length,output,output.Length,out int used,IntPtr.Zero)
            ? Decode(output.AsSpan(0,used)):null;
    }

    internal static double? Decode(ReadOnlySpan<byte> data)
    {
        // STORAGE_TEMPERATURE_DATA_DESCRIPTOR, followed by 16-byte STORAGE_TEMPERATURE_INFO entries.
        if(data.Length<24)return null;
        int count=BitConverter.ToUInt16(data[12..]);
        if(count==0 || data.Length<24+count*16)return null;
        for(int i=0;i<count;i++)
        {
            var info=data[(24+16*i)..];
            int temp=BitConverter.ToInt16(info[2..]);
            if(BitConverter.ToUInt16(info)==0 && temp is >0 and <=125)return temp;
        }
        return null;
    }

    static double? ReadSmartTemperature(uint number)
    {
        // Windows requires both access flags for IOCTL_SCSI_PASS_THROUGH.
        // This fixed SAT command only reads the 512-byte SMART attribute sector.
        using var handle=CreateFile($@"\\.\PhysicalDrive{number}",0xC0000000,3,IntPtr.Zero,3,0,IntPtr.Zero);
        if(handle.IsInvalid)return null;
        const int offset=128;
        byte[] packet=new byte[offset+512];
        packet[0]=56; // sizeof(SCSI_PASS_THROUGH) on win-x64
        packet[6]=16; // CdbLength
        packet[7]=32; // SenseInfoLength
        packet[8]=1;  // SCSI_IOCTL_DATA_IN
        BitConverter.TryWriteBytes(packet.AsSpan(12),512);
        packet[16]=2; // timeout, seconds
        packet[24]=offset;
        packet[32]=56;
        ReadOnlySpan<byte> readData=[0x85,8,0x0E,0,0xD0,0,1,0,0,0,0x4F,0,0xC2,0,0xB0,0];
        readData.CopyTo(packet.AsSpan(36));
        if(!DeviceIoControl(handle,0x4D004,packet,packet.Length,packet,packet.Length,out int used,IntPtr.Zero)
            || used<packet.Length || packet[2]!=0 || BitConverter.ToUInt32(packet,12)!=512)return null;
        return SmartTemperature(packet.AsSpan(offset));
    }

    internal static double? SmartTemperature(ReadOnlySpan<byte> sector)
    {
        if(sector.Length!=512)return null;
        int sum=0;
        foreach(var b in sector)sum+=b;
        if((sum&255)!=0)return null;
        for(int i=2;i<362;i+=12)
            if(sector[i]==194 && sector[i+5] is >0 and <=125)return sector[i+5];
        return null;
    }

}

using System.Management;
using System.Text.RegularExpressions;

namespace ThinkSystemFans;

// Null means the inventory could not be established. Never infer absence from a failed read.
sealed record HardwareInventory(HashSet<int>? Cpus,HashSet<int>? Dimms)
{
    static readonly Regex Slot=new(@"^(CPU|DIMM)\s*([1-9]\d*)$",RegexOptions.IgnoreCase);
    static readonly Regex Temperature=new(@"^(CPU|DIMM)\s*([1-9]\d*) Temp$",RegexOptions.IgnoreCase);
    internal static bool IsSlotTemperature(string name,string type)=>
        Temperature.Match(name).Groups[1].Value.Equals(type,StringComparison.OrdinalIgnoreCase);

    public void VerifySlots(int processors,int modules)
    {
        if(Cpus is not {Count:>0} || Cpus.Count!=processors)
            throw new IOException("Cannot confirm all installed CPU sockets.");
        if(Dimms is not {Count:>0} || Dimms.Count!=modules)
            throw new IOException("Cannot confirm all populated DIMM slots.");
    }
    readonly Dictionary<string,(string Label,string? Detail)> descriptions=new(StringComparer.OrdinalIgnoreCase);

    static string Clean(string? value)
    {
        var text=Regex.Replace(value?.Trim()??"", @"\s+"," ");
        return Regex.IsMatch(text,@"^(Unknown|Not Specified|Default string|None|To be filled by O\.E\.M\.)$",RegexOptions.IgnoreCase)?"":text;
    }

    internal static string CpuName(string? value)=>
        Regex.Replace(Clean(value).Replace("(R)","").Replace("(TM)",""),@"\s+(?:CPU\s+)?@.*$","").Trim();

    internal static string MemoryName(string? vendor,ulong bytes,int type,int speed)
    {
        var make=Clean(vendor);
        if(make=="Micron Technology")make="Micron";
        var generation=type switch {24=>"DDR3",26=>"DDR4",34=>"DDR5",_=>""};
        if(generation!="" && speed is >0 and <65535)generation+=$"-{speed}";
        return string.Join(" ",new[]{make,bytes>0?$"{bytes/1073741824d:0.##} GB":"",generation}.Where(x=>x.Length>0));
    }

    void DescribeSlots(string table,string field,HashSet<int>? installed)
    {
        if(installed==null)return;
        try
        {
            using var query=new ManagementObjectSearcher($"SELECT * FROM {table}");
            using var rows=query.Get();
            foreach(ManagementObject row in rows)
            using(row)
            {
                var slot=Slot.Match(Clean(row[field]?.ToString()));
                if(!int.TryParse(slot.Groups[2].Value,out int number)||!installed.Contains(number))continue;
                if(table=="Win32_Processor")
                {
                    var full=Clean(row["Name"]?.ToString());
                    if(CpuName(full) is {Length:>0} cpu)descriptions[$"CPU{number} Temp"]=(cpu,full);
                }
                else
                {
                    var part=Clean(row["PartNumber"]?.ToString());
                    var label=MemoryName(row["Manufacturer"]?.ToString(),Convert.ToUInt64(row["Capacity"]),
                        Convert.ToInt32(row["SMBIOSMemoryType"]),Convert.ToInt32(row["ConfiguredClockSpeed"]));
                    if(label.Length==0)label=part;
                    if(label.Length>0)descriptions[$"DIMM {number} Temp"]=(label,part.Length>0?part:null);
                }
            }
        }
        catch(ManagementException){ /* Optional descriptions must not affect slot detection. */ }
        catch(UnauthorizedAccessException){}
    }

    internal static HashSet<int>? Slots(string kind,IEnumerable<string> labels)
    {
        HashSet<int> found=[];
        foreach(var label in labels)
        {
            var match=Slot.Match(label.Trim());
            if(!match.Success || !match.Groups[1].Value.Equals(kind,StringComparison.OrdinalIgnoreCase)
                || !int.TryParse(match.Groups[2].Value,out int number) || !found.Add(number)) return null;
        }
        return found.Count==0?null:found;
    }

    static string[] Query(string table,string field)
    {
        using var query=new ManagementObjectSearcher($"SELECT {field} FROM {table}");
        using var rows=query.Get();
        List<string> values=[];
        foreach(ManagementObject row in rows)
            using(row) values.Add(row[field]?.ToString()??"");
        return values.ToArray();
    }

    static HashSet<int>? ReadSlots(string kind,string table,string field)
    {
        try {return Slots(kind,Query(table,field));}
        catch(Exception){return null;}
    }

    // PCI display class includes 3D controllers, but excludes a GPU's audio and USB functions.
    internal static bool IsNvidiaGpu(string id,string? deviceClass,string[] compatible)=>
        id.StartsWith(@"PCI\VEN_10DE&",StringComparison.OrdinalIgnoreCase) &&
        (string.Equals(deviceClass,"Display",StringComparison.OrdinalIgnoreCase) ||
         compatible.Any(x=>x.StartsWith(@"PCI\CC_03",StringComparison.OrdinalIgnoreCase)));

    public static int NvidiaCount()
    {
        using var query=new ManagementObjectSearcher(
            "SELECT DeviceID,PNPClass,CompatibleID FROM Win32_PnPEntity WHERE Present=TRUE AND DeviceID LIKE 'PCI%'");
        using var rows=query.Get();
        int devices=0,gpus=0;
        foreach(ManagementObject row in rows)
        using(row)
        {
            devices++;
            if(IsNvidiaGpu(row["DeviceID"]?.ToString()??"",row["PNPClass"]?.ToString(),
                row["CompatibleID"] as string[]??[]))gpus++;
        }
        if(devices==0)throw new IOException("Windows reported no PCI inventory.");
        return gpus;
    }

    public static HardwareInventory Discover()
    {
        var result=new HardwareInventory(ReadSlots("CPU","Win32_Processor","SocketDesignation"),
            ReadSlots("DIMM","Win32_PhysicalMemory","DeviceLocator"));
        result.DescribeSlots("Win32_Processor","SocketDesignation",result.Cpus);
        result.DescribeSlots("Win32_PhysicalMemory","DeviceLocator",result.Dimms);
        try
        {
            var chips=Query("Win32_PnPEntity WHERE Present=TRUE AND Name LIKE '%chipset Thermal Subsystem%'","Name")
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(chips.Length==1)
                result.descriptions["PCH Temp"]=(Regex.Replace(Clean(chips[0]).Replace("(R)",""),
                    @"\s+Thermal Subsystem.*$","",RegexOptions.IgnoreCase),chips[0]);
        }
        catch(Exception){ /* A chipset description is optional. */ }
        return result;
    }

    public bool Includes(string name)
    {
        var match=Temperature.Match(name);
        if(!match.Success || !int.TryParse(match.Groups[2].Value,out int number))return true;
        var slots=match.Groups[1].Value.Equals("CPU",StringComparison.OrdinalIgnoreCase)?Cpus:Dimms;
        return slots==null || slots.Contains(number);
    }

    public Reading[] Installed(IEnumerable<Reading> readings)
    {
        var rows=readings.Where(r=>Includes(r.Name)).ToList();
        // Missing SDRs on populated sockets must be visible even if XCC omits the record entirely.
        foreach(var name in (Cpus??[]).Order().Select(i=>$"CPU{i} Temp")
            .Concat((Dimms??[]).Order().Select(i=>$"DIMM {i} Temp")))
            if(!rows.Any(r=>r.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))
                rows.Add(new(name,"°C",null,"Installed, but no XCC temperature sensor was found"));
        return rows.Select(r=>descriptions.TryGetValue(r.Name,out var info)
            ?r with{Model=info.Label,Detail=info.Detail}:r).ToArray();
    }
}

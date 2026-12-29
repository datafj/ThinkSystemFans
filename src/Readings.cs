namespace ThinkSystemFans;

record Reading(string Name, string Unit, double? Value, string? Error = null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Model=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Detail=null)
{
    internal static (Reading? Hottest,int Available,int Total) Summary(Reading[] rows,string kind)
    {
        var sensors=rows.Where(r=>r.Unit=="°C" && (kind is "CPU" or "DIMM"
            ?kind.Equals(Settings.Group(r.Name),StringComparison.OrdinalIgnoreCase)
            :r.Name.StartsWith(kind+" ",StringComparison.Ordinal))).ToArray();
        var good=sensors.Where(Settings.Valid).ToArray();
        return (good.MaxBy(r=>r.Value),good.Length,sensors.Length);
    }
}
record Sample(DateTimeOffset At, Reading[] Sensors, int? Duty = null, string? Error = null, string? Action=null,string? Reason=null,
    ServerInfo? Server=null);

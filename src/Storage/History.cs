namespace ThinkSystemFans;

sealed class History(string directory)
{
    public volatile int Days=Settings.Default.HistoryDays;
    int lastDays;
    static string FileName(DateTimeOffset at)=>at.LocalDateTime.ToString("yyyyMMdd")+".jsonl";
    DateTime day;
    public string? Error {get;private set;}
    public void Append(Sample s)
    {
        try
        {
            Directory.CreateDirectory(directory);
            int days=Days;
            if(day!=DateTime.Today || days!=lastDays)
            {
                foreach(var file in Directory.GetFiles(directory,"????????.jsonl"))
                    if(string.CompareOrdinal(Path.GetFileName(file),FileName(DateTimeOffset.Now.AddDays(-days)))<0)
                        File.Delete(file);
                day=DateTime.Today;
                lastDays=days;
            }
            File.AppendAllText(Path.Combine(directory,FileName(s.At)),JsonSerializer.Serialize(s)+"\n");
            Error=null;
        }
        catch(Exception e){Error=e.Message;}
    }
    public IEnumerable<Sample> Load()
    {
        int days=Days;
        for(int i=days;i>=0;i--)
        {
            var file=Path.Combine(directory,FileName(DateTimeOffset.Now.AddDays(-i)));
            if(!File.Exists(file)) continue;
            using var reader=new StreamReader(File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite));
            while(reader.ReadLine() is {} line)
            {
                Sample? s;
                try{s=JsonSerializer.Deserialize<Sample>(line);}catch(JsonException){continue;}
                if(s!=null && s.At>DateTimeOffset.Now.AddDays(-days)) yield return s;
            }
        }
    }
}

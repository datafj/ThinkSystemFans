using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using Brushes=System.Windows.Media.Brushes;
using Color=System.Windows.Media.Color;
using Point=System.Windows.Point;
using MessageBox=System.Windows.MessageBox;
using Forms=System.Windows.Forms;

namespace ThinkSystemFans;

partial class Dashboard : Window
{
    const string LowDutyWarning="Below 20% is unverified. Fans may stall. Check fan feedback.";
    static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ThinkSystemFans");
    static readonly string Config=Path.Combine(Folder,"adaptive.json");
    readonly List<Sample> samples=[];
    string? selectedKey;
    readonly string?[] tabKeys=new string?[2];
    bool refreshing,eligible;
    readonly Controller controller;
    readonly History history;
    readonly DutyMemory memory=new(Path.Combine(Folder,"duty.json"));
    readonly bool allowResume;
    readonly bool demo,client;
    readonly Forms.NotifyIcon tray=new();
    readonly Forms.ToolStripMenuItem trayRestore=new("Restore automatic (restarts XCC)");
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    Sample? current;
    Settings saved=Settings.Default, draft=Settings.Default;
    bool updating=true,exiting,shutdownComplete,stale;
    string? warning;
    Task? task;

    public Dashboard(bool demo,bool client,bool test=false,bool resume=false)
    {
        this.demo=demo;
        this.client=client;
        history=new(client?Path.Combine(AppContext.BaseDirectory,"History"):Path.Combine(Folder,"History"));
        controller=new(demo,client,s=>{
            if(!demo&&!client) history.Append(s);
            Dispatcher.InvokeAsync(()=>Display(s));
        });
        InitializeComponent();
        if(!demo && File.Exists(Config))
        {
            try {saved=Settings.Load(File.ReadAllText(Config));}
            catch {warning="Invalid saved settings. Defaults loaded.";}
        }
        allowResume=resume && !demo && !client && !test && warning==null;
        Mode.Text=demo?"SIMULATION":client?"SERVICE  /  READ ONLY":"READ ONLY";
        if(demo)Hint.Text="Simulated readings only. Changes stay in this window.";
        else if(client)Hint.Text="Service monitoring is read-only. To control fans, stop the service and run the standalone app as administrator.";
        else Hint.Visibility=Visibility.Collapsed;
        InitializeProfiles();
        ApplyHistoryDays();
        SetDraft(saved);
        Switch(Overview,new RoutedEventArgs());
        if(test) return;
        tray.ContextMenuStrip=new();
        tray.ContextMenuStrip.Items.Add("Show dashboard",null,(_,_)=>Reveal());
        trayRestore.Click+=(_,_)=>OnRestore(this,new());
        tray.ContextMenuStrip.Items.Add(trayRestore);
        tray.ContextMenuStrip.Items.Add("Exit",null,(_,_)=>OnExit(this,new()));
        tray.MouseClick+=(_,e)=>{if(e.Button==Forms.MouseButtons.Left)Reveal();};
        SetIcon(null);
        tray.Visible=true;
        Closing+=(_,e)=>{
            if(shutdownComplete)return;
            e.Cancel=true;
            Hide();
        };
        Closed+=(_,_)=>{timer.Stop();tray.Visible=false;tray.Icon?.Dispose();tray.Dispose();};
        timer.Tick+=(_,_)=>{
            if(current!=null && !stale && DateTimeOffset.Now-current.At>TimeSpan.FromSeconds(saved.WatchdogSeconds))
                Display(new(DateTimeOffset.Now,[],null,$"No fresh sample for {saved.WatchdogSeconds} seconds. Verify cooling."));
            UpdateButtons();
        };
        timer.Start();
        Loaded+=async (_,_)=>{
            SavedDuty? previous=null;
            try
            {
                var past=await Task.Run(()=>demo?Enumerable.Range(1,360).Select(i=>Controller.Demo(DateTimeOffset.Now.AddSeconds((i-361)*10))).ToArray():history.Load().ToArray());
                if(!demo && !client)previous=SavedDuty.FromHistory(past,saved);
                foreach(var s in past) Record(s,false);
                ApplyHistoryDays();
            }
            catch(Exception ex){warning="History unavailable. "+ex.Message;}
            if(exiting)return;
            if(!demo && !client)
            {
                controller.PrepareStartup(memory,previous,saved,allowResume && !Dirty && !ProfilesDirty);
                if(allowResume && Controller.Elevated)Mode.Text="CHECK CONTROL";
            }
            else controller.UpdateSettings(saved);
            task=Task.Run(controller.Run);
        };
    }

    void Reveal(){Show();WindowState=WindowState.Normal;Activate();}
    void RestartElevated(object sender,RoutedEventArgs e)
    {
        if(controller.Pending || demo || client || Controller.Elevated)return;
        try
        {
            if(Program.LaunchElevated(allowResume))OnExit(this,new());
        }
        catch(System.ComponentModel.Win32Exception ex)
        {
            Notice.Text=ex.NativeErrorCode==1223?"Administrator access was cancelled. IPMI is unavailable.":ex.Message;
        }
    }
    void FitColumns(object sender,System.Windows.SizeChangedEventArgs e)
    {
        var grid=(System.Windows.Controls.DataGrid)sender;
        grid.Columns[0].Width=new DataGridLength(Math.Max(110,e.NewSize.Width-(grid==Fans?288:202)));
    }
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);
    void SetIcon(double? cpu)
    {
        using var bitmap=new Bitmap(64,64);
        using var g=Graphics.FromImage(bitmap);
        g.Clear(cpu>=60?System.Drawing.Color.Firebrick:System.Drawing.Color.FromArgb(8,105,112));
        using var font=new Font("Segoe UI",cpu>=100?22:29,System.Drawing.FontStyle.Bold);
        string label=cpu?.ToString("0")??"–";
        var size=g.MeasureString(label,font);
        g.DrawString(label,font,System.Drawing.Brushes.White,(64-size.Width)/2,(64-size.Height)/2);
        var handle=bitmap.GetHicon();
        using var icon=System.Drawing.Icon.FromHandle(handle);
        var old=tray.Icon;
        tray.Icon=(Icon)icon.Clone();
        DestroyIcon(handle);
        old?.Dispose();
        tray.Text=$"{Mode.Text}  ·  CPU {label} °C";
    }

    void ApplyHistoryDays()
    {
        history.Days=saved.HistoryDays;
        if(saved.HistoryDays==1 && Range.SelectedIndex==2)Range.SelectedIndex=1;
        AllHistory.Visibility=saved.HistoryDays==1?Visibility.Collapsed:Visibility.Visible;
        AllHistory.Content=$"{saved.HistoryDays} days";
        var cutoff=DateTimeOffset.Now.AddDays(-saved.HistoryDays);
        samples.RemoveAll(x=>x.At<cutoff);
    }
    void Record(Sample s,bool prune=true)
    {
        if(s.Sensors.Length==0 || samples.LastOrDefault()?.At>=s.At)return;
        samples.Add(s);
        if(prune && samples.Count%100==0 && samples[0].At<DateTimeOffset.Now.AddDays(-saved.HistoryDays))
        {
            var cutoff=DateTimeOffset.Now.AddDays(-saved.HistoryDays);
            samples.RemoveAll(x=>x.At<cutoff);
        }
    }
    static string ShowValue(double? value,string unit="°C")=>value is double x?$"{x:0.#} {unit}":"—";
    static string SensorLabel(Reading sensor)=>string.IsNullOrWhiteSpace(sensor.Model)
        ?sensor.Name:$"{sensor.Name} ({sensor.Model.Trim()})";
    double? ShowHottest(Reading[] rows,string kind,TextBlock metric,TextBlock detail)
    {
        var (top,count,total)=Reading.Summary(rows,kind);
        var label=top?.Name;
        if(label?.EndsWith(" Temp",StringComparison.OrdinalIgnoreCase)==true)label=label[..^5];
        if(kind=="CPU" && label!=null)label="CPU "+label[3..].TrimStart();
        metric.Text=ShowValue(top?.Value);
        var style=TemperatureDisplay.For(top?.Name??kind,top?.Value,saved.Profiles);
        metric.Foreground=style.Ink;
        detail.Text=total==0?"No data":top==null?$"0/{total} reporting":$"{label}  ·  {count}/{total}";
        metric.ToolTip=detail.ToolTip=top==null?"No current temperature":$"{SensorLabel(top)}\n{count} of {total} reporting\n{style.Hint}";
        return top?.Value;
    }
    void Display(Sample s,bool test=false)
    {
        if(DateTimeOffset.Now-s.At>TimeSpan.FromSeconds(saved.WatchdogSeconds)) s=new(DateTimeOffset.Now,[],null,"Stale service sample.");
        if(s.Server!=null)PlatformLabel.Text=s.Server.Caption;
        else if(demo)PlatformLabel.Text="LENOVO   /   SIMULATION";
        else if(s.Sensors.Length>0)PlatformLabel.Text="Server identity unavailable";
        Record(s);
        bool critical=s.Action=="Still Hot";
        if(critical && current?.Action!="Still Hot" && !test && !exiting)
            tray.ShowBalloonTip(10000,"Persistent overheating",s.Reason??"Check cooling immediately.",Forms.ToolTipIcon.Warning);
        current=s;
        stale=s.Sensors.Length==0;
        Elevate.Visibility=!demo&&!client&&!Controller.Elevated&&(stale||s.Error!=null)?Visibility.Visible:Visibility.Collapsed;
        if(s.Error?.Contains("XCC restart")==true)
        {
            warning=s.Error;
            if(!IsVisible && !exiting && !test)Reveal();
        }
        Mode.Text=demo?"SIMULATION":client?"SERVICE  /  READ ONLY":s.Duty!=null?"ADAPTIVE CONTROL":
            controller.Pending?"CHECK CONTROL":"READ ONLY";
        Stamp.Text=stale?"No live data":$"{s.At.LocalDateTime:HH:mm:ss}   ·   {saved.PollSeconds} s interval";
        var cpu=ShowHottest(s.Sensors,"CPU",Cpu,CpuDetail);
        ShowHottest(s.Sensors,"DIMM",Dimm,DimmDetail);
        ShowHottest(s.Sensors,"SSD",Ssd,SsdDetail);
        ShowHottest(s.Sensors,"HDD",Hdd,HddDetail);
        Duty.Text=ShowValue(s.Duty,"%");
        if(!test)SetIcon(cpu);
        string? issue=s.Error;
        eligible=false;
        try
        {
            saved.Check(s.Sensors,out _,running:s.Duty!=null);
            eligible=!stale && issue==null && s.Server?.Supported==true;
            if(!demo && !client && !eligible && !stale)issue??="Control requires an identified Lenovo server and controller firmware.";
        }
        catch(Exception ex){if(!stale && s.Duty==null)issue??=ex.Message;}
        Goal.Text=s.Action??(stale?"No data":issue!=null?"Check":"Monitoring");
        Goal.ToolTip=issue??s.Reason??(s.Duty==null?"Adaptive control is off.":$"Requested duty {s.Duty}%");
        refreshing=true;
        var temperatures=s.Sensors.Where(x=>x.Unit=="°C").Select(x=>{
            var (warm,hot)=saved.Profiles.For(x.Name);
            return new{Key=x.Name,Drive=Settings.Group(x.Name)=="Drive",Name=SensorLabel(x),Current=ShowValue(x.Value),
                Warm=warm==0?"—":ShowValue(warm),Hot=hot==0?"—":ShowValue(hot),
                NowStyle=TemperatureDisplay.For(x.Name,Settings.Valid(x)?x.Value:null,saved.Profiles),
                Detail=string.Join("  ",new[]{x.Detail??x.Model,x.Error}.Where(v=>v!=null)) is {Length:>0} text?text:null};
        }).ToArray();
        var main=temperatures.Where(x=>!x.Drive).ToArray();
        var drives=temperatures.Where(x=>x.Drive).ToArray();
        Temps.Content=main;
        DriveTemps.Content=drives;
        Fans.ItemsSource=s.Sensors.Where(x=>x.Unit!="°C").Select(x=>new{Key=x.Name,Name=SensorLabel(x),Requested=Duty.Text,Current=ShowValue(x.Value,x.Unit),Status=Settings.Valid(x)?"Running":"Check"}).ToArray();
        refreshing=false;
        if(!stale)
        {
            if(!s.Sensors.Any(r=>r.Name==selectedKey))SelectTabSensor();
            RestoreSelection();
        }
        static bool IsDisk(Reading r)=>Settings.Group(r.Name)=="Drive" && r.Name!="Drive telemetry";
        var faults=s.Sensors.Where(r=>!Settings.Valid(r) && !IsDisk(r)).Select(x=>x.Name+" "+(x.Error??"out of range")).Take(2);
        int missing=s.Sensors.Count(r=>IsDisk(r) && !Settings.Valid(r));
        if(missing>0)faults=faults.Append($"Drive temperatures unavailable for {missing} of {s.Sensors.Count(IsDisk)}.");
        string status=demo?"Simulated data. Hardware access is disabled." :issue??s.Reason??"Select a sensor or fan to view its history.";
        Notice.Foreground=critical?Brushes.DarkRed:new SolidColorBrush(Color.FromRgb(121,71,23));
        Notice.FontWeight=critical?FontWeights.Bold:FontWeights.Normal;
        if(critical && s.Reason!=null)status=s.Reason;
        Notice.Text=string.Join("   •   ",new[]{warning,status,memory.Warning,history.Error}.Concat(faults).Where(x=>!string.IsNullOrEmpty(x)).Distinct());
        UpdateButtons();
        DrawHistory();
    }
    bool Dirty=>draft!=saved;
    void UpdateButtons()
    {
        bool active=controller.Pending;
        Restore.IsEnabled=trayRestore.Enabled=active && !exiting;
        ExitButton.IsEnabled=!exiting;
        ExitButton.ToolTip=active?"Stops supervision. Manual fan speed may persist without temperature protection.":null;
        if(!controller.Pending && Mode.Text=="CHECK CONTROL")Mode.Text="READ ONLY";
        ProfileEditor.IsEnabled=Editor.IsEnabled=!exiting;
        SaveSettings.IsEnabled=Dirty && draft.WatchdogSeconds>=draft.PollSeconds+10;
        string? reason=demo?"Simulation only.":client?"Use the standalone app to control fans.":
            controller.Pending?"Control in progress.":!Controller.Elevated?"Administrator access required.":
            ProfilesDirty?"Save or discard changes in Profiles first.":
            Dirty?"Save or discard changes in Settings first.":!eligible?"Waiting for valid sensor readings.":null;
        Arm.IsEnabled=!exiting && reason==null;
        Arm.ToolTip=reason??"Start supervised adaptive cooling after confirmation.";
    }

    void SelectTabSensor()
    {
        if(current==null || TemperatureTabs.SelectedIndex<0)return;
        int i=TemperatureTabs.SelectedIndex;
        var keys=current.Sensors.Where(r=>r.Unit=="°C" && (Settings.Group(r.Name)=="Drive")== (i==1)).Select(r=>r.Name).ToArray();
        selectedKey=keys.Contains(tabKeys[i])?tabKeys[i]:keys.FirstOrDefault();
    }
    void ChangeTab(object sender,SelectionChangedEventArgs e)
    {
        if(e.OriginalSource!=TemperatureTabs || current==null)return;
        SelectTabSensor();
        RestoreSelection();
        DrawHistory();
    }
    void SelectSensor(object sender,SelectionChangedEventArgs e)
    {
        if(refreshing || sender is not System.Windows.Controls.DataGrid grid || grid.SelectedValue is not string key)return;
        selectedKey=key;
        if(grid!=Fans)tabKeys[TemperatureTabs.SelectedIndex]=key;
        RestoreSelection();
        DrawHistory();
    }
    void GridReady(object sender,RoutedEventArgs e)=>RestoreSelection();
    void RestoreSelection()
    {
        if(refreshing)return;
        refreshing=true;
        try
        {
            Fans.SelectedValue=selectedKey;
            foreach(var host in new[]{Temps,DriveTemps})
                if(VisualTreeHelper.GetChildrenCount(host)>0 && VisualTreeHelper.GetChild(host,0) is System.Windows.Controls.DataGrid grid)
                    grid.SelectedValue=selectedKey;
        }
        finally {refreshing=false;}
    }
    void Switch(object sender,RoutedEventArgs e)
    {
        bool overview=sender==Overview;
        MainPanel.Visibility=overview?Visibility.Visible:Visibility.Collapsed;
        ProfileEditor.Visibility=sender==Profiles?Visibility.Visible:Visibility.Collapsed;
        Editor.Visibility=sender==Edit?Visibility.Visible:Visibility.Collapsed;
        var active=new SolidColorBrush(Color.FromRgb(9,110,113));
        Overview.Background=overview?active:Brushes.SlateGray;
        Profiles.Background=sender==Profiles?active:Brushes.SlateGray;
        Edit.Background=sender==Edit?active:Brushes.SlateGray;
    }
    void SetDraft(Settings s)
    {
        updating=true;
        Floor.Value=s.Minimum;
        CoolingMargin.Value=s.CoolingMargin;
        WarmTime.Value=s.WarmSeconds;
        WaitMinutes.Value=s.CoolMinutes;
        WaitSeconds.Value=s.WaitSeconds;
        RaiseStep.Value=s.Increase;
        ReduceStep.Value=s.Reduction;
        Poll.Value=s.PollSeconds;
        WatchdogTime.Value=s.WatchdogSeconds;
        HotTime.Value=s.HotSeconds;
        Retention.Value=s.HistoryDays;
        updating=false;
        Adjust(this,new());
    }
    void Adjust(object sender,RoutedEventArgs e)
    {
        if(updating)return;
        draft=new((int)Floor.Value,(int)WaitMinutes.Value,(int)RaiseStep.Value,(int)WaitSeconds.Value)
        {
            Profiles=saved.Profiles,CoolingMargin=(int)CoolingMargin.Value,WarmSeconds=(int)WarmTime.Value,
            Reduction=(int)ReduceStep.Value,PollSeconds=(int)Poll.Value,
            WatchdogSeconds=(int)WatchdogTime.Value,HotSeconds=(int)HotTime.Value,HistoryDays=(int)Retention.Value
        };
        ReduceLabel.Text=$"Cooling reduction     −{draft.Reduction}%";
        MarginLabel.Text=$"Cooling margin     {draft.CoolingMargin} °C";
        ConfirmLabel.Text=$"Warm confirmation time     {draft.WarmSeconds} s";
        PollLabel.Text=$"Temperature polling interval     {draft.PollSeconds} s";
        WatchdogLabel.Text=$"Watchdog timeout     {draft.WatchdogSeconds} s";
        HotLabel.Text=$"Hot warning delay     {draft.HotSeconds} s";
        DaysLabel.Text=$"History retention     {draft.HistoryDays} "+(draft.HistoryDays==1?"day":"days");
        bool invalid=draft.WatchdogSeconds<draft.PollSeconds+10;
        SaveSettings.ToolTip=invalid?$"Increase the watchdog timeout to at least {draft.PollSeconds+10} s.":null;
        FloorLabel.Text=$"Minimum duty     {draft.Minimum}%";
        WaitLabel.Text=$"Cool time before reducing     {draft.CoolMinutes} min";
        DelayLabel.Text=$"Wait between increases     {draft.WaitSeconds} s";
        StepLabel.Text=$"Warm increase     +{draft.Increase}%";
        UpdateButtons();
    }
    void Redraw(object sender,RoutedEventArgs e)
    {
        if(!updating)DrawHistory();
    }
    void Reset(object sender,RoutedEventArgs e)=>SetDraft(Settings.Default);
    void Discard(object sender,RoutedEventArgs e)=>SetDraft(saved);
    void Save(object sender,RoutedEventArgs e)
    {
        try
        {
            draft.Validate();
            if(controller.Pending && draft.Minimum<20 && draft.Minimum<saved.Minimum &&
                MessageBox.Show(this,LowDutyWarning+$" Apply a {draft.Minimum}% minimum during control?",
                    "Low fan duty",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            SaveConfiguration(draft,"Settings");
        }
        catch(Exception ex){MessageBox.Show(ex.Message);}
    }
    void SaveConfiguration(Settings next,string page)
    {
        next.Validate();
        if(!demo)
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Config+".tmp",JsonSerializer.Serialize(next));
            File.Move(Config+".tmp",Config,true);
        }
        saved=next;
        ApplyHistoryDays();
        draft=draft with{Profiles=saved.Profiles};
        controller.UpdateSettings(saved);
        if(current!=null)Display(current,demo);
        UpdateButtons();
        Notice.Text=(demo?$"{page} applied in simulation.":controller.Pending?$"{page} saved for the next reading.":$"{page} saved. No fan commands sent.")+" "+warning;
    }
    void OnArm(object sender,RoutedEventArgs e)
    {
        if(!Arm.IsEnabled || Dirty || ProfilesDirty || current?.Server is not {} server)return;
        if(saved.Minimum<20 && MessageBox.Show(this,LowDutyWarning+$" Continue with a {saved.Minimum}% minimum?",
            "Low fan duty",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        if(MessageBox.Show(this,$"{server.Caption}\nConfirm that this server and firmware support the Lenovo fan override command.\n\nStart adaptive fan control at {memory.StartingDuty(saved)}%? After a stable exit, the next normal launch resumes automatically. Warm increases wait {saved.WaitSeconds} seconds between steps. Hot immediately requests 100%. If still Hot after {saved.HotSeconds} seconds, a warning appears and fans stay at 100%. Confirm cooling coverage and stop other controllers. Never leave unattended or run during firmware updates.\n\nManual restore, application crashes, watchdog timeouts or three consecutive fan command failures request an XCC cold restart. Recovery is unverified.\n\nExit stops supervision without restoring automatic control. Fans may stay at the last manual speed even if temperatures rise. Proceed?",
            "Authorize fan override and XCC restart",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        if(!Arm.IsEnabled || current?.Server!=server || DateTimeOffset.Now-current.At>TimeSpan.FromSeconds(saved.WatchdogSeconds))return;
        warning=null;
        controller.Start(saved,server);
        Switch(Overview,new());
        Notice.Text="Checking server, firmware, sensors and watchdog…";
        UpdateButtons();
    }
    void OnRestore(object sender,RoutedEventArgs e)
    {
        if(exiting || !controller.Pending)return;
        Reveal();
        if(MessageBox.Show(this,"Restoring automatic fan control requests an XCC cold restart and can disconnect its console. Continue?",
            "Restart XCC?",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        if(exiting)return;
        controller.Restore();
        Notice.Text="Stopping control. Wait for watchdog status and verify cooling.";
    }
    async void OnExit(object sender,RoutedEventArgs e)
    {
        if(exiting)return;
        exiting=true;
        UpdateButtons();
        Notice.Text="Stopping monitoring and watchdog…";
        controller.Stop();
        if(task!=null)await task;
        if(client && !demo)
        {
            try {await MonitorService.StopClientService();}
            catch(Exception ex){MessageBox.Show("Could not confirm monitor service shutdown. "+ex.Message);}
        }
        shutdownComplete=true;
        Close();
    }

    void DrawHistory()
    {
        var sensor=current?.Sensors.FirstOrDefault(x=>x.Name==selectedKey);
        HistorySensor.Text=sensor!=null?SensorLabel(sensor):selectedKey??"Select a sensor or fan";
        HistorySensor.ToolTip=HistorySensor.Text;
        Plot.Children.Clear();
        if(selectedKey is not string name || Plot.ActualWidth<100)return;
        var now=DateTimeOffset.Now;
        double span=Range.SelectedIndex switch{1=>86400,2=>saved.HistoryDays*86400d,_=>3600};
        var from=now.AddSeconds(-span);
        string unit="";
        List<Point> points=[];
        foreach(var s in samples)
        {
            if(s.At<from)continue;
            var r=Array.Find(s.Sensors,x=>x.Name==name);
            if(r?.Value is not double y || !Settings.Valid(r))continue;
            unit=r.Unit;
            points.Add(new((s.At-from).TotalSeconds/span,y));
        }
        double step=unit=="RPM"?500:5;
        double min=points.Count==0?0:Math.Max(0,Math.Floor(points.Min(p=>p.Y)/step-1)*step);
        double max=points.Count==0?100:Math.Ceiling(points.Max(p=>p.Y)/step+1)*step;
        Chart(Plot,points,min,max,unit,from.ToString(span>86400?"MMM d":"HH:mm"),"Now",saved.WatchdogSeconds/span);
    }
    static void Chart(Canvas canvas,List<Point> points,double min,double max,string unit,string start,string end,double gap=2)
    {
        canvas.Children.Clear();
        double left=unit=="RPM"?88:62,w=canvas.ActualWidth-left-20,h=canvas.ActualHeight-42;
        if(w<20||h<15)return;
        void Label(string s,double x,double y)
        {
            var label=new TextBlock{Text=s,FontSize=12,Foreground=Brushes.SlateGray};
            Canvas.SetLeft(label,x);Canvas.SetTop(label,y);canvas.Children.Add(label);
        }
        for(int i=0;i<=4;i++)
        {
            double y=10+h*i/4;
            Label($"{max-(max-min)*i/4:0.#} {unit}",0,y-8);
            canvas.Children.Add(new System.Windows.Shapes.Line{X1=left,X2=left+w,Y1=y,Y2=y,Stroke=Brushes.AliceBlue,StrokeThickness=2});
        }
        Label(start,left,16+h);Label(end,left+w-30,16+h);
        if(points.Count==0){Label("Waiting for readings",left+16,h/2);return;}
        var path=new StreamGeometry();
        Point last=new();
        using(var ctx=path.Open())
        {
            double prev=-10;
            foreach(var p in points)
            {
                last=new(left+w*p.X,10+h*(max-p.Y)/(max-min));
                if(p.X-prev>gap)ctx.BeginFigure(last,false,false);
                else ctx.LineTo(last,true,false);
                prev=p.X;
            }
        }
        canvas.Children.Add(new System.Windows.Shapes.Path{Data=path,Stroke=Brushes.Teal,StrokeThickness=2});
        var dot=new System.Windows.Shapes.Ellipse{Width=8,Height=8,Fill=Brushes.Teal};
        Canvas.SetLeft(dot,last.X-4);Canvas.SetTop(dot,last.Y-4);canvas.Children.Add(dot);
    }
}

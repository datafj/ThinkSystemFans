using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Point=System.Windows.Point;

namespace ThinkSystemFans;

partial class Dashboard
{
    public void SmokeTest()
    {
        ShowHottest([new("CPU1 Temp","°C",35),new("CPU2 Temp","°C",42)],"CPU",Cpu,CpuDetail);
        ShowHottest([new("DIMM 1 Temp","°C",null),new("DIMM 6 Temp","°C",36)],"DIMM",Dimm,DimmDetail);
        if(CpuDetail.Text!="CPU 2  ·  2/2" || DimmDetail.Text!="DIMM 6  ·  1/2")throw new Exception("Temperature card details");
        if(SensorLabel(new("HDD 1","°C",37,Model:"ATA OOS22000G"))!="HDD 1 (ATA OOS22000G)" ||
           SensorLabel(new("SSD 0","°C",null,Model:"CT4000P310SSD8"))!="SSD 0 (CT4000P310SSD8)" ||
           SensorLabel(new("CPU1 Temp","°C",38))!="CPU1 Temp")throw new Exception("Sensor labels");
        for(int i=360;i>0;i--) Record(Controller.Demo(DateTimeOffset.Now.AddSeconds(-10*i)));
        var sample=Controller.Demo(DateTimeOffset.Now);
        Display(sample,true);
        if(Fans.Items.Count!=3||selectedKey!="CPU1 Temp"||Ssd.Text=="—"||Hdd.Text=="—")throw new Exception("Dashboard data");
        var root=(FrameworkElement)Content;
        root.Measure(new System.Windows.Size(1100,770));root.Arrange(new Rect(0,0,1100,770));root.UpdateLayout();
        DrawHistory();
        root.UpdateLayout();
        if(MainPanel.ActualWidth<1000 || Plot.Children.Count<10)throw new Exception("Dashboard layout");
        if(VisualTreeHelper.GetChild(Temps,0) is not System.Windows.Controls.DataGrid {Items.Count:12} ||
            Temps.ActualHeight<MainPanel.ActualHeight*0.7)throw new Exception("Main temperature tab");
        double height=Temps.ActualHeight;
        TemperatureTabs.SelectedIndex=1;
        Display(sample,true);
        root.UpdateLayout();
        if(TemperatureTabs.SelectedIndex!=1 || Math.Abs(DriveTemps.ActualHeight-height)>1 ||
            VisualTreeHelper.GetChild(DriveTemps,0) is not System.Windows.Controls.DataGrid {Items.Count:3})
            throw new Exception("Full-height drive tab after refresh");
        var list=(System.Windows.Controls.DataGrid)VisualTreeHelper.GetChild(DriveTemps,0);
        list.SelectedIndex=1;
        if(selectedKey!="HDD 0")throw new Exception("Drive selection");
        Display(sample,true);
        root.UpdateLayout();
        if(selectedKey!="HDD 0" || !HistorySensor.Text.StartsWith("HDD 0") || list.SelectedIndex!=1)throw new Exception("Drive history after refresh");
        Fans.SelectedIndex=1;
        if(selectedKey!="Fan 2 Tach")throw new Exception("Fan history");
        TemperatureTabs.SelectedIndex=0;
        if(selectedKey!="CPU1 Temp")throw new Exception("Main history");
        root.Measure(new System.Windows.Size(1100,860));root.Arrange(new Rect(0,0,1100,860));root.UpdateLayout();
        DrawHistory();
        root.UpdateLayout();
        void Capture(string path)
        {
            var bitmap=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output=File.Create(path);
            encoder.Save(output);
        }
        Capture("artifacts/preview.png");
        TemperatureTabs.SelectedIndex=1;
        root.UpdateLayout();
        Capture("artifacts/drives-preview.png");
        Switch(Profiles,new());
        root.Measure(new System.Windows.Size(1100,770));
        root.Arrange(new Rect(0,0,1100,770));
        root.UpdateLayout();
        if(ProfileEditor.Child is ScrollViewer {ScrollableHeight:>0} profileScroll)
            throw new Exception($"Profiles overflow by {profileScroll.ScrollableHeight} at 1100 × 770");
        if(fields.Count!=8 || fields["GPU"].Warm.Text!="75" || fields["GPU"].Hot.Text!="85" || fields["Exhaust"].Warm.Text!="45" || fields["Exhaust"].Hot.Text!="65" ||
            ProfileEditor.Visibility!=Visibility.Visible || SaveProfiles.IsEnabled)throw new Exception("Profile page defaults");
        Capture("artifacts/profiles-preview.png");
        fields["CPU"].Warm.Text="75";
        root.UpdateLayout();
        if(ProfileEditor.Child is ScrollViewer {ScrollableHeight:>0})throw new Exception("Profile validation causes scrolling");
        if(SaveProfiles.IsEnabled || ProfileError.Text=="")throw new Exception("Invalid profile accepted");
        fields["CPU"].Warm.Text="25";
        Floor.Value=35;
        if(!SaveProfiles.IsEnabled || !Dirty)throw new Exception("Independent profile draft");
        SaveProfileChanges(this,new());
        if(saved.Minimum!=20 || !Dirty || ProfilesDirty || saved.Profiles.CPU.Warm!=25 ||
            !Cpu.ToolTip.ToString()!.Contains("25 °C"))throw new Exception("Profile save or card update");
        ResetProfiles(this,new());
        if(!ProfilesDirty || fields["CPU"].Warm.Text!="65")throw new Exception("Profile reset");
        Save(this,new());
        if(!ProfilesDirty || saved.Profiles.CPU.Warm!=25)throw new Exception("Settings changed profiles");
        DiscardProfiles(this,new());
        if(ProfilesDirty || fields["CPU"].Warm.Text!="25")throw new Exception("Profile discard");
        ResetProfiles(this,new());
        SaveProfileChanges(this,new());
        Reset(this,new());
        Save(this,new());
        Switch(Edit,new());
        root.UpdateLayout();
        if(Editor.Child is ScrollViewer {ScrollableHeight:>0})throw new Exception("Settings overflow in demo");
        Capture("artifacts/settings-preview.png");
        Poll.Value=30;
        CoolingMargin.Value=4;
        WarmTime.Value=45;
        if(SaveSettings.IsEnabled)throw new Exception("Watchdog margin");
        WatchdogTime.Value=50;
        Retention.Value=14;
        ReduceStep.Value=4;
        HotTime.Value=45;
        if(!SaveSettings.IsEnabled)throw new Exception("Valid timing blocked");
        Save(this,new());
        if(history.Days!=14 || saved is not {PollSeconds:30,WatchdogSeconds:50,HotSeconds:45,Reduction:4,CoolingMargin:4,WarmSeconds:45} ||
            !Stamp.Text.Contains("30 s interval"))throw new Exception("Monitor settings");
        Reset(this,new());
        Save(this,new());
        controller.Running=true;
        UpdateButtons();
        if(!Editor.IsEnabled || !Floor.IsEnabled)throw new Exception("Live settings locked");
        Floor.Value=0;
        // Check the standalone layout during control.
        Hint.Visibility=Visibility.Collapsed;
        root.Measure(new System.Windows.Size(1100,770));
        root.Arrange(new Rect(0,0,1100,770));
        root.UpdateLayout();
        if(Editor.Child is ScrollViewer {ScrollableHeight:>0} scroll)
            throw new Exception($"Settings overflow by {scroll.ScrollableHeight} at 1100 × 770");
        RaiseStep.Value=1;
        WaitMinutes.Value=1;
        WaitSeconds.Value=10;
        if(Math.Abs(Floor.ActualWidth-Poll.ActualWidth)>1)throw new Exception("Unequal settings columns");
        foreach(var (left,right) in new (FrameworkElement,FrameworkElement)[]{
            (FloorLabel,PollLabel),(Floor,Poll),(MarginLabel,ConfirmLabel),(CoolingMargin,WarmTime),
            (WaitLabel,WatchdogLabel),(WaitMinutes,WatchdogTime),
            (ReduceLabel,HotLabel),(ReduceStep,HotTime),(DelayLabel,DaysLabel),(WaitSeconds,Retention)})
            if(Math.Abs(left.TranslatePoint(new Point(),Editor).Y-right.TranslatePoint(new Point(),Editor).Y)>0.01)
                throw new Exception($"Settings rows misaligned at {left.Name}");
        foreach(var label in new[]{FloorLabel,MarginLabel,ConfirmLabel,WaitLabel,ReduceLabel,DelayLabel,StepLabel,PollLabel,WatchdogLabel,HotLabel,DaysLabel})
            if(label.ToolTip is not TextBlock {Text.Length:>0})throw new Exception($"Missing help for {label.Name}");
        if(draft!=new Settings(0,1,1,10))throw new Exception("Minimum slider values");
        Floor.Value=100;
        RaiseStep.Value=100;
        WaitMinutes.Value=60;
        WaitSeconds.Value=600;
        if(draft!=new Settings(100,60,100,600))throw new Exception("Maximum slider values");
        Save(this,new());
        if(Dirty || saved!=new Settings(100,60,100,600))throw new Exception("Save during control");
        controller.Running=false;
        Floor.Value=35;
        if(draft.Minimum!=35 || !Dirty || !SaveSettings.IsEnabled)throw new Exception("Adaptive settings");
        Discard(this,new());
        if(Dirty)throw new Exception("Discard settings");
        Display(sample with{At=DateTimeOffset.Now,Action="Still Hot",Duty=100,Reason="Check cooling immediately."},true);
        if(Goal.Text!="Still Hot" || !Notice.Text.Contains("Check cooling immediately.") || Notice.FontWeight!=FontWeights.Bold)
            throw new Exception("Persistent heat warning");
    }
}

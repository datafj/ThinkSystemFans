using System.Windows;
using System.Windows.Automation;
using TextBox=System.Windows.Controls.TextBox;
using TextBlock=System.Windows.Controls.TextBlock;

namespace ThinkSystemFans;

partial class Dashboard
{
    readonly Dictionary<string,(TextBox Warm,TextBox Hot)> fields=new();
    TemperatureBands? profileDraft;
    bool ProfilesDirty=>profileDraft!=saved.Profiles;
    bool fillingProfiles;

    void InitializeProfiles()
    {
        foreach(string type in TemperatureBands.Types)
        {
            ProfileRows.Children.Add(new TextBlock{Text=type,Margin=new Thickness(12,0,0,0),
                VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeights.SemiBold});
            TextBox Field(string level)
            {
                var box=new TextBox();
                AutomationProperties.SetName(box,$"{type} {level} temperature in Celsius");
                box.GotKeyboardFocus+=(_,_)=>box.SelectAll();
                box.TextChanged+=(_,_)=>ReadProfiles();
                ProfileRows.Children.Add(box);
                return box;
            }
            fields.Add(type,(Field("Warm"),Field("Hot")));
        }
        FillProfiles(saved.Profiles);
    }

    void FillProfiles(TemperatureBands values)
    {
        fillingProfiles=true;
        foreach(var (type,row) in fields)
        {
            var band=values.For(type);
            row.Warm.Text=band.Warm.ToString();
            row.Hot.Text=band.Hot.ToString();
        }
        fillingProfiles=false;
        ReadProfiles();
    }

    void ReadProfiles()
    {
        if(fillingProfiles)return;
        var bands=new Dictionary<string,Band>();
        ProfileError.Text="";
        foreach(var (type,row) in fields)
        {
            int.TryParse(row.Warm.Text,out int warm);
            int.TryParse(row.Hot.Text,out int hot);
            var band=new Band(warm,hot);
            if(!band.Valid)
            {
                ProfileError.Text=warm is <1 or >125 || hot is <1 or >125
                    ?$"Enter whole temperatures from 1 to 125 °C for {type}."
                    :$"Set {type} Warm below Hot.";
                break;
            }
            bands.Add(type,band);
        }
        profileDraft=ProfileError.Text.Length==0
            ?new(bands["CPU"],bands["DIMM"],bands["PCH"],bands["Ambient"],bands["Exhaust"],bands["SSD"],bands["HDD"]){GPU=bands["GPU"]}
            :null;
        SaveProfiles.IsEnabled=ProfilesDirty && profileDraft!=null;
        UpdateButtons();
    }

    void ResetProfiles(object sender,RoutedEventArgs e)=>FillProfiles(TemperatureBands.Default);
    void DiscardProfiles(object sender,RoutedEventArgs e)=>FillProfiles(saved.Profiles);
    void SaveProfileChanges(object sender,RoutedEventArgs e)
    {
        if(profileDraft==null || !ProfilesDirty)return;
        try
        {
            SaveConfiguration(saved with{Profiles=profileDraft},"Profiles");
            FillProfiles(saved.Profiles);
        }
        catch(Exception ex){System.Windows.MessageBox.Show(ex.Message);}
    }
}

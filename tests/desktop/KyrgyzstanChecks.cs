using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Media;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Data;
using TruckRadio.Desktop;
using TruckRadio.Domain;

internal static partial class Program
{
    private static async Task KyrgyzstanChecks()
    {
        var frozen=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
        var package=frozen.WithTransmit(TransmitRadioAddition.Load(Path.Combine(root,TransmitRadioAddition.RelativePath),frozen));
        var preset=GeographyPreset.Load(Path.Combine(root,GeographyPreset.RelativePath),package);
        var kazakhstan=KazakhstanGeographyAddition.Load(Path.Combine(root,KazakhstanGeographyAddition.RelativePath),package);
        var before=kazakhstan.Apply(package.CreateMap(preset.ProfileId,preset.ArrayIds));
        var extra=KyrgyzstanGeographyAddition.Load(Path.Combine(root,KyrgyzstanGeographyAddition.RelativePath),package);
        var after=extra.Apply(before);
        Assert(before.Cities.Count==2120&&after.Cities.Count==2119,"adding Kant and removing two tiny emitting centers changes total 2120 to 2119");
        Assert(after.Cities.Count(c=>c.RegionId=="ets2:region:kyrgyzstan")==6&&after.Cities.Count(c=>c.RegionId=="ets2:region:kazakhstan")==61,"six Kyrgyzstan centers and 61 Kazakhstan centers");
        Assert(after.Cities.Where(c=>c.RegionId!="ets2:region:kyrgyzstan").SequenceEqual(before.Cities.Where(c=>c.RegionId!="ets2:region:kyrgyzstan")),"all other regions retain their exact points and ordering");
        foreach(var city in before.Cities.Where(c=>c.RegionId=="ets2:region:kyrgyzstan")) {
            double multiplier=extra.OriginalRadii[city.Id];var actual=after.Cities.SingleOrDefault(c=>c.Id==city.Id);
            Assert(multiplier==0?actual is null:actual==city with{RelativeRadius=multiplier},"original identity/coordinate/noise preserved with population radius: "+city.GameName);
        }
        Assert(after.Cities.Single(c=>c.GameName=="kgmanas").RelativeRadius==.5,"Manas near Bishkek uses village population 5592");
        var rows=JsonNode.Parse(File.ReadAllText(Path.Combine(root,KyrgyzstanGeographyAddition.RelativePath)))!["originalCities"]!.AsArray();
        Assert(after.Cities.Single(c=>c.GameName=="kgjalalbd").RelativeRadius==1&&rows.Single(c=>c!["gameName"]!.GetValue<string>()=="kgjalalbd")!["name"]!.GetValue<string>()=="Жалалабат","Jalalabat retains its game label and independent population radius");
        var kant=after.Cities.Single(c=>c.GameName=="kg_kant");
        var reception=CoverageCalculator.Evaluate(new(kant.X,kant.Z),after.Cities,after.Regions,after.Stations);
        Assert(reception.NearestCity?.GameName=="kg_kant"&&reception.AvailableStations.Count(s=>s.RegionId=="ets2:region:kyrgyzstan")==12,"Kant is a real center exposing the same 12 regional station identities");
        Assert(after.Stations.SequenceEqual(before.Stations)&&after.Regions.SequenceEqual(before.Regions)&&after.StreamKeys.SequenceEqual(before.StreamKeys),"station addresses/IDs and regional radii are unchanged");
        var suusamyr=before.Cities.Single(c=>c.GameName=="suusamyr");
        var adjacent=after.Cities.Single(c=>c.GameName=="bishkek");
        Assert(!after.Cities.Any(c=>c.GameName is "suusamyr" or "sarytash"),"tiny settlements do not create their own coverage centers");
        var neighborOnly=CoverageCalculator.Evaluate(new(suusamyr.X,suusamyr.Z),[adjacent],after.Regions,after.Stations);
        Assert(neighborOnly.NearestCity==adjacent&&neighborOnly.AvailableStations.Any(s=>s.RegionId=="ets2:region:kyrgyzstan"),"zero-radius settlement is not a forced exclusion of neighboring radio");
        Assert(ReferenceEquals((extra with{Enabled=false}).Apply(before),before),"disabled Kyrgyzstan addition restores the original map");
        bool twice=false;try{extra.Apply(after);}catch(InvalidDataException){twice=true;}
        Assert(twice,"applying the same additional Kant twice is rejected");
        var source=File.ReadAllText(Path.Combine(root,KyrgyzstanGeographyAddition.RelativePath));
        foreach(var mode in new[]{"snapshot","country","coordinate","population","radius","original-coordinate","original-id","duplicate-original"}) {
            var doc=JsonNode.Parse(source)!;
            if(mode=="snapshot")doc["snapshot"]="wrong";
            if(mode=="country")doc["cities"]![0]!["regionId"]="ets2:region:kazakhstan";
            if(mode=="coordinate")doc["cities"]![0]!["x"]=0;
            if(mode=="population")doc["cities"]![0]!["population"]=300;
            if(mode=="radius")doc["cities"]![0]!["relativeRadius"]=1.6;
            if(mode=="original-coordinate")doc["originalCities"]![0]!["x"]=0;
            if(mode=="original-id")doc["originalCities"]![0]!["id"]="wrong";
            if(mode=="duplicate-original")doc["originalCities"]![1]=doc["originalCities"]![0]!.DeepClone();
            var path=Path.Combine(lab,"invalid-kyrgyzstan-"+mode+".json");File.WriteAllText(path,doc.ToJsonString());
            bool rejected=false;try{KyrgyzstanGeographyAddition.Load(path,package);}catch(InvalidDataException){rejected=true;}
            Assert(rejected,"invalid Kyrgyzstan data fail explicitly: "+mode);
        }
        await using(var session=LabSession(package,_=>new FakePlayer())) {
            await session.PrepareAsync(preset.ProfileId,preset.ArrayIds,addition:kazakhstan,kyrgyzstan:extra);
            Assert(session.Map.Cities.Count==2119&&session.Map.Cities.Any(c=>c.GameName=="kg_kant"),"session preparation applies both country additions");
        }
        var endpoint=new TruckRadio.Telemetry.TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);
        using var writer=new LabPublisher(endpoint);
        var vm=LabModel(root,p=>LabSession(p,_=>new FakePlayer(),endpoint:endpoint),liveEndpoint:endpoint);
        try {await vm.InitializeAsync();Assert(vm.Ready&&vm.Geography.Contains("2117"),"actual view-model initialization includes Kyrgyzstan without requiring live game");}
        finally{await vm.CloseAsync();}
    }

    private static async Task DarkWindowsWithoutActivation(Uri origin)
    {
        await AppearanceSettingsChecks();
        var directory=Path.Combine(lab,"legacy-light");Directory.CreateDirectory(directory);
        var legacy=Path.Combine(directory,"appearance.json");File.WriteAllText(legacy,"{\"schemaVersion\":1,\"theme\":\"Light\"}");var original=File.ReadAllBytes(legacy);
        var sink=new SilentSink();MixedAudioPlayer? player=null;
        var vm=LabModel(root,p=>LabSession(p,_=>player=new MixedAudioPlayer(Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2"),Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json"),_=>new(new Uri(origin,"/tone/low"),AudioFormat.Mp3),origin,sink)),new DesktopSettingsStore(directory));
        var main=new MainWindow{DataContext=vm,ShowActivated=false};
        try {
            main.Show();await vm.InitializeAsync();await System.Threading.Tasks.Task.Delay(100);main.UpdateLayout();
            Assert(main.FindName("ThemeToggle") is null&&((SolidColorBrush)main.Background).Color==(Color)ColorConverter.ConvertFromString("#151B23"),"real player window opens dark without a theme selector");
            SaveWindow(main,"dark-player.png");
            vm.Selected=vm.Visible.First(s=>s.Entry.Playable);vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);
            await Until(()=>player?.Capture is {Frames:>12000},12000);
            long generation=vm.Current!.Generation,frames=sink.Frames;
            foreach(var kind in Enum.GetValues<PlayerPanel>()) {
                var panel=new AuxiliaryWindow(kind,vm,null){Owner=main,ShowActivated=false};
                try {panel.Show();await System.Threading.Tasks.Task.Delay(120);panel.UpdateLayout();
                    Assert(((SolidColorBrush)panel.Background).Color==(Color)ColorConverter.ConvertFromString("#151B23")&&panel.FindName("SettingsTheme") is null,"auxiliary panel is dark with no theme selector: "+kind);
                    SaveWindow(panel,"dark-"+kind+".png");
                }finally{panel.Close();}
            }
            Assert(vm.Current.Generation==generation&&vm.Current.PlayRequested&&sink.Frames>frames&&player!.Status.StartedSessions==1,"constructing and closing all dark panels preserves real PCM and station generation");
            Assert(File.ReadAllBytes(legacy).SequenceEqual(original),"legacy Light file remains unchanged and cannot restore light UI");
        }finally{await vm.CloseAsync();main.Close();}
    }
}

using System.IO;
using System.Text.Json.Nodes;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Data;
using TruckRadio.Desktop;
using TruckRadio.Domain;
using TruckRadio.Telemetry;

internal static partial class Program
{
    private static async Task TransmitChecks()
    {
        var frozen=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
        var local=TransmitRadioAddition.Load(Path.Combine(root,TransmitRadioAddition.RelativePath),frozen);
        var package=frozen.WithTransmit(local);
        var preset=GeographyPreset.Load(Path.Combine(root,GeographyPreset.RelativePath),package);
        var kaz=KazakhstanGeographyAddition.Load(Path.Combine(root,KazakhstanGeographyAddition.RelativePath),package);
        var original=frozen.CreateMap(preset.ProfileId,preset.ArrayIds);
        var map=kaz.Apply(package.CreateMap(preset.ProfileId,preset.ArrayIds));
        Assert(map.Cities.Count==2120&&package.Stations.Count==frozen.Stations.Count+1,"one local station / two centers and 29 emitting Kazakhstan nodes loaded");
        Assert(map.Stations.Count(s=>s.RegionId=="ets2:region:russia")==34&&map.Stations.Count(s=>s.Id==TransmitRadioAddition.StationId)==1,"34 Russian stations retained and Transmit is not duplicated");
        Assert(frozen.CreateMap(preset.ProfileId,preset.ArrayIds).Cities.SequenceEqual(original.Cities)&&
            original.Cities.Where(c=>c.RegionId!="ets2:region:kazakhstan").All(c=>map.Cities.Contains(c))&&
            frozen.Stations.All(s=>package.Stations.Contains(s)),"frozen projection, other regions and existing station entries remain unchanged after approved Kazakhstan radius overrides");
        var corrected=JapanGeographyCorrection.Load(Path.Combine(root,JapanGeographyCorrection.RelativePath),package).Apply(map,package);
        Assert(local.Cities.All(c=>corrected.Cities.Single(n=>n.Id==c.Id)==c),"Japan correction cannot translate local Russian coverage points");
        foreach(var city in local.Cities) {
            var result=CoverageCalculator.Evaluate(new(city.X,city.Z),map.Cities,map.Regions,map.Stations);
            var eligible=StationReception.Eligible(result);
            Assert(eligible.Contains(TransmitRadioAddition.StationId)&&map.Stations.Count(s=>s.RegionId=="ets2:region:russia"&&eligible.Contains(s.Id))==34,
                "city exposes 34 Russian stations plus Transmit: "+city.GameName);
            Assert(result.Regions.Single(r=>r.RegionId==TransmitRadioAddition.RegionId).Q==0,"full local signal at confirmed city node: "+city.GameName);
        }
        var first=local.Cities[0];var last=local.Cities[1];
        var middle=CoverageCalculator.Evaluate(new((first.X+last.X)/2,(first.Z+last.Z)/2),map.Cities,map.Regions,map.Stations);
        Assert(middle.AvailableStations.Count(s=>s.Id==TransmitRadioAddition.StationId)==1,"overlapping local circles expose one station row");
        var regionalCities=map.Cities.Where(c=>c.RegionId is "ets2:region:russia" or TransmitRadioAddition.RegionId).ToArray();
        var distant=CoverageCalculator.Evaluate(new(first.X+100000,first.Z+100000),regionalCities,map.Regions,map.Stations);
        Assert(!distant.AvailableStations.Any(s=>s.Id==TransmitRadioAddition.StationId)&&distant.AvailableStations.Count(s=>s.RegionId=="ets2:region:russia")==34,
            "local region never becomes a distant nearest fallback; Russian fallback preserved");
        var dlc=package.CreateMap("ets2:profile:dlc",["ets2:array:cities"]);
        Assert(!dlc.Stations.Any(s=>s.Id==TransmitRadioAddition.StationId)&&!dlc.Cities.Any(c=>c.RegionId==TransmitRadioAddition.RegionId),"local addition applies only to Quper profile");
        Assert(package.CreateMap(preset.ProfileId,[]).Cities.Count==0,"failed or empty geography cannot enable Auto through local centers");
        Assert(frozen.WithTransmit(local with{Enabled=false}).Stations.SequenceEqual(frozen.Stations),"disabled local file restores the frozen station set");
        var coordinator=new RadioCoordinator(map,_=>0);
        var russian=map.Stations.First(s=>s.RegionId=="ets2:region:russia");
        coordinator.Dispatch(0,new SelectManual(russian.Id));coordinator.DrainActions();
        coordinator.Dispatch(1,new Frames([new("ets2","1.61",1,"test","s",1,1,true,false,true,first.X,first.Z)]));
        coordinator.Dispatch(2,new AudioFeedback(coordinator.State.Generation,AudioFeedbackKind.Playing,1));
        long generation=coordinator.State.Generation;
        coordinator.Dispatch(3,new SetAuto());coordinator.Dispatch(4,new Frames([new("ets2","1.61",1,"test","s",2,2,true,false,true,last.X,last.Z)]));
        Assert(coordinator.State.Generation==generation&&coordinator.State.StationId==russian.Id,"local addition does not force Auto away from an equally strong playing Russian station");
        var source=File.ReadAllText(Path.Combine(root,TransmitRadioAddition.RelativePath));
        var invalid=Path.Combine(lab,"transmit-invalid.json");
        foreach(string mode in new[]{"snapshot","url","duplicate","coordinate","region"}) {
            var doc=JsonNode.Parse(source)!;
            if(mode=="snapshot")doc["snapshot"]="wrong";
            if(mode=="url")doc["station"]!["url"]="http://127.0.0.1/private";
            if(mode=="duplicate")doc["cities"]![1]=doc["cities"]![0]!.DeepClone();
            if(mode=="coordinate")doc["cities"]![0]!["x"]=0;
            if(mode=="region")doc["cities"]![0]!["regionId"]="ets2:region:russia";
            File.WriteAllText(invalid,doc.ToJsonString());bool rejected=false;
            try{TransmitRadioAddition.Load(invalid,frozen);}catch(InvalidDataException){rejected=true;}
            Assert(rejected,"invalid local radio addition rejected: "+mode);
        }
        var endpoint=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);
        using var writer=new LabPublisher(endpoint);long now=0,sequence=0;
        var settings=new DesktopSettingsStore(Path.Combine(lab,"transmit-preferences"));
        for(int launch=0;launch<2;launch++) {
            var fake=new FakePlayer();RadioSession? session=null;AudioSource? resolved=null;
            var vm=new RadioViewModel(root,p=>session=LabSession(p,resolve=>{resolved=resolve(TransmitRadioAddition.StationId);return fake;},
                endpoint:endpoint,milliseconds:()=>now),settings,liveEndpoint:endpoint);
            try {
                await vm.InitializeAsync();
                Assert(vm.Ready&&session!.Map.Cities.Count==2117&&!vm.Current!.PlayRequested,"consumer loads both additions without opening audio: "+launch);
                async Task Frame(CoverageCity city) {now+=250;writer.Publish(++sequence,city.X,city.Z);await vm.TickAsync();}
                for(int i=0;i<3;i++)await Frame(first);
                Assert(vm.Visible.Count==35&&vm.Visible.Count(r=>r.Entry.Id==TransmitRadioAddition.StationId)==1,"consumer list contains exactly 34 plus one at Vologda: "+launch);
                if(launch==0) {
                    vm.Selected=vm.Visible.Single(r=>r.Entry.Id==TransmitRadioAddition.StationId);
                    vm.FavoriteCommand.Execute(null);await Until(()=>!vm.Busy);
                    vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);
                    Assert(resolved?.Address.AbsoluteUri==local.Station.Address,"real session resolves local station to its official stream URL");
                    fake.Feedback.Enqueue(new(vm.Current!.Generation,AudioFeedbackKind.Playing));await Frame(last);
                    Assert(vm.Visible[0].Entry.Id==TransmitRadioAddition.StationId&&vm.Visible[0].IsPlaying&&vm.Visible.Count==35,"Transmit plays across both centers and stays highlighted at top");
                    await Frame(last with{X=last.X+100000,Z=last.Z+100000});
                    Assert(vm.Current!.Q is >2&&vm.SignalTarget==0,"manual local station still gets zero-signal reception outside its availability circle");
                } else Assert(vm.FavoriteStationIds.Contains(TransmitRadioAddition.StationId),"local favorite survives relaunch with stable station identity");
            } finally{await vm.CloseAsync();}
        }
    }
    private static async Task TransmitPublicCheck()
    {
        Directory.CreateDirectory(lab);
        var package=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
        var local=TransmitRadioAddition.Load(Path.Combine(root,TransmitRadioAddition.RelativePath),package);
        await using var service=new AudioService(Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2"),
            Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json"),_=>new(new Uri(local.Station.Address!),AudioFormat.Auto));
        await service.ApplyAsync(new(1,0,1,AudioActionKind.Play,local.Station.Id,local.Station.RegionId,0,null));
        await service.FlushAsync();await Until(()=>service.Capture is {Frames:>10000}||service.LastFailure is not null,15000);
        SaveNew("transmit-transport.json",new{capture=service.Capture,failure=service.LastFailure,physicalAudio=false});
        Assert(service.LastFailure is null&&service.Capture is {Frames:>10000},"official Transmit stream decoded by the production transport and native decoder without audio device");
        SaveNew("transmit-public.json",new{passed=true,capture=service.Capture,physicalAudio=false,liveGame=false});
    }
}

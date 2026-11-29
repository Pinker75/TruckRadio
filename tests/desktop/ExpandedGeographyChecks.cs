using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using TruckRadio.Application;
using TruckRadio.Data;
using TruckRadio.Desktop;
using TruckRadio.Domain;
using TruckRadio.Telemetry;
using SelectionMode = TruckRadio.Application.SelectionMode;

internal static partial class Program
{
    private static async Task ExpandedGeographyChecks()
    {
        Directory.CreateDirectory(lab);
        var package=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
        string presetPath=Path.Combine(root,GeographyPreset.RelativePath);
        var preset=GeographyPreset.Load(presetPath,package);
        var map=package.CreateMap(preset.ProfileId,preset.ArrayIds);
        Assert(preset.ArrayIds.Count==53&&map.Cities.Count==2096&&map.Cities.Select(c=>c.RegionId).Distinct().Count()==150,"approved 53 arrays / 2096 records / 150 geographical regions");
        var original=package.CreateMap(preset.ProfileId,preset.ArrayIds.Take(51).ToArray());
        Assert(map.Cities.Take(2068).SequenceEqual(original.Cities)&&map.Cities.Select(c=>c.Id).Distinct().Count()==2096,"original point IDs, coordinates, radii, noise multipliers and order retained without name dedup");
        Assert(preset.ArrayIds[^2]=="ets2:array:cities_roex_pm_ua_common"&&preset.ArrayIds[^1]=="ets2:array:cities_romania_extended","Ukraine then Romania appended in approved order");
        Assert(!preset.ArrayIds.Any(a=>a is "ets2:array:cities_yks_turkey" or "ets2:array:cities_yksrsk" or "ets2:array:cities_jrr_b" or "ets2:array:cities_japan_standalone"),"alternative placements are not mixed into the expanded profile");
        string valid=File.ReadAllText(presetPath), fixture=Path.Combine(lab,"preset-fixture.json");
        var mutations=new (string Name,Action<JsonObject> Edit)[] {
            ("wrong snapshot",o=>o["snapshot"]=new string('0',64)),
            ("wrong profile",o=>o["profileId"]="ets2:profile:dlc"),
            ("wrong version",o=>o["schemaVersion"]=2),
            ("wrong id",o=>o["id"]="other"),
            ("unknown field",o=>o["unknown"]=true),
            ("empty selection",o=>o["arrayIds"]=new JsonArray()),
            ("unknown array",o=>o["arrayIds"]![0]="ets2:array:unknown"),
            ("duplicate array",o=>o["arrayIds"]![1]=o["arrayIds"]![0]!.GetValue<string>()),
            ("removed array",o=>o["arrayIds"]!.AsArray().RemoveAt(0)),
            ("reordered arrays",o=> {var a=o["arrayIds"]!.AsArray();string s=a[0]!.GetValue<string>();a[0]=a[1]!.GetValue<string>();a[1]=s;}),
            ("null array",o=>o["arrayIds"]![0]=null)
        };
        void Rejected(string name) {
            bool rejected=false;try{GeographyPreset.Load(fixture,package);}catch(InvalidDataException){rejected=true;}
            Assert(rejected,"preset rejected: "+name);
        }
        foreach(var (name,edit) in mutations){var o=JsonNode.Parse(valid)!.AsObject();edit(o);File.WriteAllText(fixture,o.ToJsonString());Rejected(name);}
        File.WriteAllText(fixture,"{");Rejected("malformed JSON");
        File.WriteAllText(fixture,valid.Replace("\"schemaVersion\": 1","\"schemaVersion\": 1, \"schemaVersion\": 1"));Rejected("duplicate property");
        File.WriteAllText(fixture,new string(' ',32769));Rejected("oversize file");
        File.Delete(fixture);Rejected("missing file");

        var route=new[]{("chongju","ets2:region:koreadpr"),("dandong","ets2:region:china_ln"),("amagasaki","ets2:region:japan_osaka")};
        var positions=route.Select(r=>map.Cities.First(c=>c.GameName==r.Item1&&c.RegionId==r.Item2)).ToArray();
        foreach(var point in positions) {
            var full=CoverageCalculator.Evaluate(new(point.X,point.Z),map.Cities,map.Regions,map.Stations);
            var old=CoverageCalculator.Evaluate(new(point.X,point.Z),original.Cities,original.Regions,original.Stations);
            Assert(full.BestRegionId==point.RegionId&&full.BestRegionId==old.BestRegionId&&full.Regions.Single(r=>r.RegionId==point.RegionId).Q==0,"expanded geography retains Asia point and q=0: "+point.GameName);
            var region=map.Regions.Single(r=>r.Id==point.RegionId);double radius=7500*region.RelativeRadius*point.RelativeRadius;
            var offset=new WorldPosition(point.X+radius*.3,point.Z);
            var one=CoverageCalculator.Evaluate(offset,[point],map.Regions,map.Stations).Regions.Single(r=>r.RegionId==point.RegionId);
            double expected=Math.Abs(offset.X-point.X)/7500/region.RelativeRadius/point.RelativeRadius*point.RelativeWhitenoise;
            Assert(one.Q==expected&&one.IsWithinCoverage&&ReceptionCalculator.Evaluate(one.Q,.05,.05,.5).NoiseVolume==Math.Min(.05,Math.Max(0,expected*expected-.15)*.05),"unchanged radius, sequential q calculation and noise: "+point.GameName);
        }
        Assert(positions[0].RegionId=="ets2:region:koreadpr"&&positions[1].RegionId.StartsWith("ets2:region:china",StringComparison.Ordinal)&&positions[2].RegionId.StartsWith("ets2:region:japan",StringComparison.Ordinal),"synthetic route covers North Korea, China and relocated Japan");
        var runtimeMap=JapanGeographyCorrection.Load(Path.Combine(root,JapanGeographyCorrection.RelativePath),package).Apply(map,package);
        var runtimePositions=positions.Select(p=>runtimeMap.Cities.Single(c=>c.Id==p.Id)).ToArray();
        for(int launch=0;launch<2;launch++) {
            var endpoint=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);
            using var writer=new LabPublisher(endpoint);var fake=new FakePlayer();RadioSession? session=null;long now=0,sample=0;
            var vm=LabModel(root,p=>session=LabSession(p,_=>fake,endpoint:endpoint,milliseconds:()=>now),liveEndpoint:endpoint);
            try {
                await vm.InitializeAsync();
                Assert(vm.Ready&&session!.Map.Cities.Count==2117&&vm.Current is {Mode:SelectionMode.Manual,PlayRequested:false,Playback:PlaybackState.Stopped}&&fake.Actions.Count==0,"default preset loads at launch/relaunch without audio: "+launch);
                async Task Frame(CoverageCity point,long delta=100) {now+=delta;writer.Publish(++sample,point.X,point.Z);await vm.TickAsync();}
                for(int i=0;i<3;i++)await Frame(runtimePositions[0]);
                vm.AutoCommand.Execute(null);await Until(()=>!vm.Busy);
                vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);
                foreach(var point in runtimePositions) {
                    for(int i=0;i<3;i++)await Frame(point);
                    Assert(vm.Current!.Q is {} q&&StationReception.Percent(q)==100&&vm.Current.PlayRequested,"route chooses full-signal candidates without Arrays edits or another Play: "+point.GameName);
                    fake.Feedback.Enqueue(new(vm.Current.Generation,AudioFeedbackKind.Playing));await Frame(point);
                }
                int starts=fake.Actions.Count(a=>a.Kind==AudioActionKind.Play);
                vm.StopCommand.Execute(null);await Until(()=>!vm.Busy);
                foreach(var point in runtimePositions)for(int i=0;i<3;i++)await Frame(point,100000);
                Assert(vm.Current is {PlayRequested:false,Playback:PlaybackState.Stopped}&&starts==fake.Actions.Count(a=>a.Kind==AudioActionKind.Play),"Stop cancels route playback across later regions");
            }finally{await vm.CloseAsync();}
        }
        // A corrupt/missing preset must leave a usable Manual catalogue, with Auto disabled.
        string brokenRoot=Path.Combine(lab,"broken-preset-root");
        string catalogRoot=Path.Combine(root,"data/catalogs/ets2");
        foreach(string file in Directory.EnumerateFiles(catalogRoot,"*",SearchOption.AllDirectories)) {
            string destination=Path.Combine(brokenRoot,"data/catalogs/ets2",Path.GetRelativePath(catalogRoot,file));Directory.CreateDirectory(Path.GetDirectoryName(destination)!);File.Copy(file,destination);
        }
        string localFile=Path.Combine(brokenRoot,TransmitRadioAddition.RelativePath);Directory.CreateDirectory(Path.GetDirectoryName(localFile)!);
        File.Copy(Path.Combine(root,TransmitRadioAddition.RelativePath),localFile);
        foreach(bool missing in new[]{true,false}) {
            if(!missing){string path=Path.Combine(brokenRoot,GeographyPreset.RelativePath);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,"{}");}
            var endpoint=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);int creations=0;
            var vm=LabModel(brokenRoot,p=>LabSession(p,_=>{creations++;return new FakePlayer();},endpoint:endpoint),liveEndpoint:endpoint);
            try {
                await vm.InitializeAsync();
                Assert(vm.Ready&&vm.Visible.Count>0&&!vm.AutoCommand.CanExecute(null)&&vm.Current is {Mode:SelectionMode.Manual,PlayRequested:false,Playback:PlaybackState.Stopped}&&creations==0&&vm.Geography.Contains("Auto недоступен"),"missing/corrupt preset preserves Manual catalogue without fallback or audio: "+missing);
                vm.ArrayText="cities,cities_beyond";vm.ApplyMapCommand.Execute(null);await Until(()=>!vm.Busy);
                Assert(vm.AutoCommand.CanExecute(null)&&vm.Current is {PlayRequested:false,Playback:PlaybackState.Stopped},"explicit diagnostic geography can recover after invalid preset");
            }finally{await vm.CloseAsync();}
        }
        var durations=new List<double>();for(int i=0;i<150;i++) {
            var point=positions[i%3];var watch=Stopwatch.StartNew();
            CoverageCalculator.Evaluate(new(point.X+i,point.Z),map.Cities,map.Regions,map.Stations);durations.Add(watch.Elapsed.TotalMilliseconds);
        }
        double p95=durations.Order().ElementAt((int)Math.Ceiling(durations.Count*.95)-1);
        Assert(p95<100,"expanded geography calculation p95 below 100 ms");
        SaveNew("geography-results.json",new{passed=true,checks,arrays=53,cities=2096,regions=150,calculationP95Milliseconds=p95,physicalAudio=false,liveGame=false});
    }

    private static async Task ExpandedGeographyVisual()
    {
        Directory.CreateDirectory(lab);int audioCreations=0;
        var endpoint=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);
        var vm=LabModel(root,p=>LabSession(p,_=>{audioCreations++;return new FakePlayer();},endpoint:endpoint),liveEndpoint:endpoint);
        var window=new MainWindow{DataContext=vm,ShowActivated=false};
        try {
            window.Show();await vm.InitializeAsync();await Task.Delay(250);window.UpdateLayout();SaveWindow(window,"expanded-window.png");
            window.Width=window.MinWidth;window.Height=window.MinHeight;window.UpdateLayout();SaveWindow(window,"expanded-window-minimum.png");
            Assert(vm.Ready&&vm.Geography.Contains("2117")&&vm.Current is {PlayRequested:false,Playback:PlaybackState.Stopped}&&audioCreations==0,"visible expanded pilot starts stopped without audio");
            SaveNew("visual-results.json",new{passed=true,checks,audioCreations,physicalAudio=false,liveGame=false});
        }finally{await vm.CloseAsync();window.Close();}
    }
}

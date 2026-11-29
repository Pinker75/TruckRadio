using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using TruckRadio.Application;
using TruckRadio.Data;
using TruckRadio.Desktop;
using TruckRadio.Domain;
using TruckRadio.Telemetry;

internal static partial class Program
{
    private static async Task JapanCorrectionChecks()
    {
        Directory.CreateDirectory(lab);
        var package=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
        var preset=GeographyPreset.Load(Path.Combine(root,GeographyPreset.RelativePath),package);
        var path=Path.Combine(root,JapanGeographyCorrection.RelativePath);
        var correction=JapanGeographyCorrection.Load(path,package);
        var original=package.CreateMap(preset.ProfileId,preset.ArrayIds);
        var corrected=correction.Apply(original,package);
        var japan=package.CreateMap(preset.ProfileId,[JapanGeographyCorrection.ArrayId]).Cities.Select(c=>c.Id).ToHashSet();
        Assert(corrected.Cities.Count==2096&&corrected.Cities.Zip(original.Cities).Count(p=>p.First!=p.Second)==65,"only 65 selected Japanese records move, retaining all 2096 IDs and order");
        Assert(corrected.Cities.Zip(original.Cities).All(p=>japan.Contains(p.Second.Id)
            ?p.First==p.Second with{X=p.Second.X+JapanGeographyCorrection.OffsetX,Z=p.Second.Z+JapanGeographyCorrection.OffsetZ}:p.First==p.Second),"other countries and all city radii, noise multipliers and region links remain exact");
        Assert(corrected.Stations.SequenceEqual(original.Stations)&&corrected.Regions.SequenceEqual(original.Regions)&&corrected.StreamKeys.SequenceEqual(original.StreamKeys),"station candidates, regional radii and addresses are unchanged");
        Assert(package.CreateMap(preset.ProfileId,preset.ArrayIds).Cities.SequenceEqual(original.Cities),"frozen catalogue projection remains unmodified after correction");
        Assert(ReferenceEquals(new JapanGeographyCorrection(false).Apply(original,package),original),"disabled correction returns original geography");
        var dlc=package.CreateMap("ets2:profile:dlc",[JapanGeographyCorrection.ArrayId]);
        Assert(ReferenceEquals(correction.Apply(dlc,package),dlc),"Quper correction cannot move the DLC profile");
        var standalone=package.CreateMap(preset.ProfileId,["ets2:array:cities_japan_standalone"]);
        Assert(correction.Apply(standalone,package).Cities.SequenceEqual(standalone.Cities),"alternative standalone placement is never shifted");
        var text=File.ReadAllText(path);var fixture=Path.Combine(lab,"correction-fixture.json");
        foreach(var (name,edit) in new (string,Action<JsonObject>)[]{
            ("snapshot",o=>o["snapshot"]=new string('0',64)),("profile",o=>o["profileId"]="ets2:profile:dlc"),
            ("array",o=>o["arrayId"]="ets2:array:cities"),("shift",o=>o["offsetZ"]=0),
            ("version",o=>o["schemaVersion"]=2),("unknown field",o=>o["other"]=true)}) {
            var value=JsonNode.Parse(text)!.AsObject();edit(value);File.WriteAllText(fixture,value.ToJsonString());
            bool rejected=false;try{JapanGeographyCorrection.Load(fixture,package);}catch(InvalidDataException){rejected=true;}
            Assert(rejected,"incompatible correction rejected: "+name);
        }
        File.WriteAllText(fixture,text.Replace("\"enabled\": true","\"enabled\": true, \"enabled\": false"));
        bool duplicate=false;try{JapanGeographyCorrection.Load(fixture,package);}catch(InvalidDataException){duplicate=true;}Assert(duplicate,"duplicate correction fields rejected");
        File.Delete(fixture);bool missing=false;try{JapanGeographyCorrection.Load(fixture,package);}catch(InvalidDataException){missing=true;}Assert(missing,"missing correction fails visibly instead of silently restoring wrong Japan");
        File.WriteAllText(fixture,text.Replace("\"enabled\": true","\"enabled\": false"));
        Assert(!JapanGeographyCorrection.Load(fixture,package).Enabled,"explicit disabled file is a reversible fallback");
        var points=new List<(string City,WorldPosition Point,string Region)>();
        using(var evidence=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"lab/geography-japan/20261109-tokushima/five-point-comparison.json"))))
            foreach(var item in evidence.RootElement.GetProperty("observations").EnumerateArray()) {
                var name=item.GetProperty("city").GetString()!;var p=item.GetProperty("observedPosition");var point=new WorldPosition(p.GetProperty("x").GetDouble(),p.GetProperty("z").GetDouble());
                string region=name is "tokushima" or "miyoshi"?"ets2:region:japan_tokushima":"ets2:region:japan_osaka";
                points.Add((name,point,region));
                var coverage=CoverageCalculator.Evaluate(point,corrected.Cities,corrected.Regions,corrected.Stations);
                Assert(coverage.BestRegionId==region&&coverage.AvailableStations.Any(s=>s.RegionId==region),"observed city receives expected region after correction: "+name);
            }
        var addition=KazakhstanGeographyAddition.Load(Path.Combine(root,KazakhstanGeographyAddition.RelativePath),package);
        var localRadio=TransmitRadioAddition.Load(Path.Combine(root,TransmitRadioAddition.RelativePath),package);
        var runtimeCorrected=addition.Apply(localRadio.Apply(corrected,true));
        var endpoint=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);using var writer=new LabPublisher(endpoint);
        var fake=new FakePlayer();RadioSession? session=null;long sample=0;
        var vm=new RadioViewModel(root,p=>session=LabSession(p,_=>fake,endpoint:endpoint),liveEndpoint:endpoint);
        try {
            await vm.InitializeAsync();
            Assert(vm.Ready&&session!.Map.Cities.SequenceEqual(runtimeCorrected.Cities)&&!vm.Current!.PlayRequested&&vm.Geography.Contains("перенос"),"normal live initialization loads correction once without starting audio");
            foreach(var item in points) {
                for(int i=0;i<3;i++){writer.Publish(++sample,item.Point.X,item.Point.Z);await vm.TickAsync();}
                Assert(vm.Visible.Any(s=>s.Entry.RegionId==item.Region),"consumer choices include corrected local stations: "+item.City);
                if(sample==3){vm.AutoCommand.Execute(null);await Until(()=>!vm.Busy);vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);}
                var local=CoverageCalculator.Evaluate(item.Point,session!.Map.Cities,session.Map.Regions,session.Map.Stations);
                var availableRegions=local.AvailableStations.Select(s=>s.RegionId).ToHashSet();
                double best=local.Regions.Where(r=>availableRegions.Contains(r.RegionId)).Max(r=>StationReception.Percent(r.Q));
                Assert(local.AvailableStations.Any(s=>s.Id==vm.Current!.StationId)&&vm.Current!.Q is {} q&&Math.Abs(StationReception.Percent(q)-best)<1e-9,"Auto chooses a strongest corrected candidate, allowing equally strong regions: "+item.City);
            }
            await session!.PrepareAsync(preset.ProfileId,preset.ArrayIds,correction,addition);
            await session.PrepareAsync(preset.ProfileId,preset.ArrayIds,correction,addition);
            Assert(session.Map.Cities.SequenceEqual(runtimeCorrected.Cities),"repeated preparation always starts from source and cannot accumulate a double shift");
        }finally{await vm.CloseAsync();}
        SaveNew("japan-results.json",new{passed=true,checks,liveGame=false,physicalAudio=false,remoteJapanVerified=false});
    }
}

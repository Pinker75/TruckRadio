using System.IO;
using System.Text.Json.Nodes;
using TruckRadio.Application;
using TruckRadio.Data;
using TruckRadio.Domain;
using SelectionMode=TruckRadio.Application.SelectionMode;

internal static partial class Program
{
    private static async Task KazakhstanChecks()
    {
        var package=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
        var preset=GeographyPreset.Load(Path.Combine(root,GeographyPreset.RelativePath),package);
        var original=package.CreateMap(preset.ProfileId,preset.ArrayIds);
        var addition=KazakhstanGeographyAddition.Load(Path.Combine(root,KazakhstanGeographyAddition.RelativePath),package);
        var map=addition.Apply(original);
        Assert(map.Cities.Count==2118&&map.Cities.Where(c=>c.RegionId!="ets2:region:kazakhstan").SequenceEqual(original.Cities.Where(c=>c.RegionId!="ets2:region:kazakhstan")),"Kazakhstan policy preserves every other region's coordinates, radii and ordering");
        Assert(map.Cities.Count(c=>c.RegionId=="ets2:region:kazakhstan")==61,"all Kazakhstan data produce exactly 61 emitting centers");
        foreach(var city in original.Cities.Where(c=>c.RegionId=="ets2:region:kazakhstan")) {
            double radius=addition.OriginalRadii[city.Id];var actualCity=map.Cities.SingleOrDefault(c=>c.Id==city.Id);
            Assert(radius==0?actualCity is null:actualCity==(city with{RelativeRadius=radius}),"original point keeps identity, coordinate and noise; approved radius or no emitting center: "+city.GameName);
        }
        Assert(map.Stations.SequenceEqual(original.Stations)&&map.Regions.SequenceEqual(original.Regions)&&map.StreamKeys.SequenceEqual(original.StreamKeys),"station catalog, regional radii and stream identities remain unchanged");
        Assert(ReferenceEquals((addition with{Enabled=false}).Apply(original),original),"disabled addition restores original map without editing frozen catalog");
        foreach(var city in addition.Cities) {
            var reception=CoverageCalculator.Evaluate(new(city.X,city.Z),map.Cities,map.Regions,map.Stations);
            Assert(reception.NearestCity?.GameName==city.GameName&&reception.NearestCity.RegionId=="ets2:region:kazakhstan","visible installed map city resolves to Kazakhstan: "+city.GameName);
            Assert(reception.AvailableStations.Count(s=>s.RegionId=="ets2:region:kazakhstan")==14,"all 14 existing Kazakhstan station identities become available: "+city.GameName);
        }
        var position=new WorldPosition(221535.93863411061,-97613.40751755238);
        Assert(CoverageCalculator.Evaluate(position,original.Cities,original.Regions,original.Stations).NearestCity?.GameName=="rubtsovsk","reported position reproduces original erroneous nearest-city fallback");
        var actual=CoverageCalculator.Evaluate(position,map.Cities,map.Regions,map.Stations);
        Assert(actual.NearestCity?.GameName=="semey"&&actual.AvailableStations.Any(s=>s.RegionId=="ets2:region:kazakhstan"),"reported position now resolves to Semey and exposes Kazakhstan streams");
        var first=addition.Cities[0];var last=addition.Cities[1];
        for(int step=0;step<=10;step++) {
            var p=new WorldPosition(first.X+(last.X-first.X)*step/10,first.Z+(last.Z-first.Z)*step/10);
            Assert(CoverageCalculator.Evaluate(p,map.Cities,map.Regions,map.Stations).AvailableStations.Any(s=>s.RegionId=="ets2:region:kazakhstan"),"Kazakhstan coverage continues between city centers: sample "+step);
        }
        var rub=original.Cities.First(c=>c.GameName=="rubtsovsk");
        Assert(CoverageCalculator.Evaluate(new(rub.X,rub.Z),map.Cities,map.Regions,map.Stations).NearestCity?.GameName=="rubtsovsk","Russian city retains its own nearest zone, without forcing country by broad rectangle");
        var path=Path.Combine(lab,"kazakhstan-invalid.json");
        var source=File.ReadAllText(Path.Combine(root,KazakhstanGeographyAddition.RelativePath));
        foreach(var mode in new[]{"snapshot","country","coordinate","duplicate","original-coordinate","original-id"}) {
            var doc=JsonNode.Parse(source)!;
            if(mode=="snapshot")doc["snapshot"]="wrong";
            if(mode=="country")doc["cities"]![0]!["regionId"]="ets2:region:russia";
            if(mode=="coordinate")doc["cities"]![0]!["x"]=0;
            if(mode=="duplicate")doc["cities"]![1]=doc["cities"]![0]!.DeepClone();
            if(mode=="original-coordinate")doc["originalCities"]![0]!["x"]=0;
            if(mode=="original-id")doc["originalCities"]![0]!["id"]="city:unknown";
            File.WriteAllText(path,doc.ToJsonString());bool rejected=false;
            try{KazakhstanGeographyAddition.Load(path,package);}catch(InvalidDataException){rejected=true;}
            Assert(rejected,"invalid geographic addition fails visibly: "+mode);
        }
        var fake=new FakePlayer();
        await using(var session=LabSession(package,_=>fake)) {
            await session.PrepareAsync(preset.ProfileId,preset.ArrayIds,addition:addition);
            await session.PrepareAsync(preset.ProfileId,preset.ArrayIds,addition:addition);
            Assert(session.Map.Cities.Count==2118,"repeated prepare reloads a fresh map without duplicating new cities");
            await session.DispatchAsync(new SetAuto());await session.DispatchAsync(new Play());
            for(int i=0;i<3;i++)await session.ReplayAsync(new(first.X,first.Z));
            Assert(session.State.Mode==SelectionMode.Auto&&package.Stations.Single(s=>s.Id==session.State.StationId).RegionId=="ets2:region:kazakhstan","Auto selects Kazakhstan at Semey center through the real coordinator");
        }
    }
}

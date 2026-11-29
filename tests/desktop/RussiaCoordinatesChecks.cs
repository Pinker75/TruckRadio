using System.IO;
using System.Text.Json.Nodes;
using TruckRadio.Data;

internal static partial class Program
{
    private static async Task RussiaCoordinatesChecks()
    {
        var frozen=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
        var package=frozen.WithTransmit(TransmitRadioAddition.Load(Path.Combine(root,TransmitRadioAddition.RelativePath),frozen));
        var preset=GeographyPreset.Load(Path.Combine(root,GeographyPreset.RelativePath),package);
        var kz=KazakhstanGeographyAddition.Load(Path.Combine(root,KazakhstanGeographyAddition.RelativePath),package);
        var kg=KyrgyzstanGeographyAddition.Load(Path.Combine(root,KyrgyzstanGeographyAddition.RelativePath),package);
        var ca=CentralAsiaGeographyCorrection.Load(Path.Combine(root,CentralAsiaGeographyCorrection.RelativePath),package);
        var before=ca.Apply(kg.Apply(kz.Apply(package.CreateMap(preset.ProfileId,preset.ArrayIds))));
        var correction=RussiaCoordinatesCorrection.Load(Path.Combine(root,RussiaCoordinatesCorrection.RelativePath),package);
        var after=correction.Apply(before);
        Assert(correction.Cities.Count==64&&before.Cities.Count==2117&&after.Cities.Count==2117,"64 coordinate overrides preserve total and every duplicate row");
        Assert(after.Cities.Select(c=>c.Id).SequenceEqual(before.Cities.Select(c=>c.Id)),"all city IDs and ordering retained");
        Assert(after.Regions.SequenceEqual(before.Regions)&&after.Stations.SequenceEqual(before.Stations)&&after.StreamKeys.SequenceEqual(before.StreamKeys)&&after.Favorites.SequenceEqual(before.Favorites),"regions, stations, streams and favorites unchanged");
        foreach(var city in before.Cities) {
            var actual=after.Cities.Single(c=>c.Id==city.Id);
            Assert(actual==(correction.Cities.TryGetValue(city.Id,out var row)?city with{X=row.X,Z=row.Z}:city),"only approved X/Z may change: "+city.Id);
        }
        Assert(before.Cities.Count(c=>correction.Cities.TryGetValue(c.Id,out var r)&&r.MapGameName!=c.GameName)==36,"36 aliases are explicit metadata, not replacement city IDs");
        foreach(var pair in new[]{("khandyga","khandyga2"),("nizhnii","nizhniyyy"),("rostov_","rostovvel_pr"),("ustn","ust_nera1")}) {
            var old=before.Cities.Single(c=>c.GameName==pair.Item1);var updated=after.Cities.Single(c=>c.Id==old.Id);var target=correction.Cities[old.Id];
            Assert(target.MapGameName==pair.Item2&&updated==old with{X=target.X,Z=target.Z},"approved new alias preserves identity and all coverage parameters: "+pair.Item1);
        }
        var moscow=after.Cities.Single(c=>c.GameName=="moscow");
        Assert(correction.Cities[moscow.Id].MapGameName=="moscow_pr"&&moscow.X!=before.Cities.Single(c=>c.Id==moscow.Id).X,"Moscow keeps original identity while adopting current node");
        Assert(after.Cities.Single(c=>c.GameName=="soviet").RelativeRadius==1&&after.Cities.Single(c=>c.GameName=="covetcky").RelativeRadius==1.25,"both Sovietsky radii remain distinct and approved merge is not inferred");
        Assert(after.Cities.Count(c=>c.GameName=="petersburg")==2&&after.Cities.Count(c=>c.GameName=="shatsk_mr")==2,"parallel Petersburg and Shatsk entries are not merged");
        Assert(after.Cities.Single(c=>c.GameName=="derbent").RegionId=="ets2:region:uzbekistan","Uzbek Derbent is not altered by Russian alias");
        Assert(correction.Apply(after).Cities.SequenceEqual(after.Cities),"coordinate correction is idempotent");
        Assert(ReferenceEquals((correction with{Enabled=false}).Apply(before),before),"disabled correction returns original map");
        var source=File.ReadAllText(Path.Combine(root,RussiaCoordinatesCorrection.RelativePath));
        foreach(var mode in new[]{"snapshot","id","country","original-coordinate","radius","noise","alias","target","duplicate","missing","small-same-token"}) {
            var doc=JsonNode.Parse(source)!;var rows=doc["originalCities"]!.AsArray();var row=rows[0]!;
            if(mode=="snapshot")doc["snapshot"]="wrong";
            if(mode=="id")row["id"]="wrong";
            if(mode=="country")row["regionId"]="ets2:region:uzbekistan";
            if(mode=="original-coordinate")row["x"]=0;
            if(mode=="radius")row["relativeRadius"]=99;
            if(mode=="noise")row["relativeWhitenoise"]=99;
            if(mode=="alias")row["mapGameName"]="bad alias";
            if(mode=="target")row["correctedX"]=1e30;
            if(mode=="duplicate")rows[1]=row.DeepClone();
            if(mode=="missing")rows.RemoveAt(0);
            if(mode=="small-same-token") {row["mapGameName"]=row["gameName"]!.DeepClone();row["correctedX"]=row["x"]!.DeepClone();row["correctedZ"]=row["z"]!.DeepClone();}
            var path=Path.Combine(lab,"invalid-russia-"+mode+".json");File.WriteAllText(path,doc.ToJsonString());
            bool rejected=false;try{RussiaCoordinatesCorrection.Load(path,package);}catch(InvalidDataException){rejected=true;}
            Assert(rejected,"invalid Russia override explicitly rejected: "+mode);
        }
        await using var session=LabSession(package,_=>new FakePlayer());
        await session.PrepareAsync(preset.ProfileId,preset.ArrayIds,addition:kz,kyrgyzstan:kg,centralAsia:ca,russia:correction);
        Assert(session.Map.Cities.SequenceEqual(after.Cities),"session integrates all approved geography corrections");
        var endpoint=new TruckRadio.Telemetry.TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);
        using var writer=new LabPublisher(endpoint);TruckRadio.Desktop.RadioSession? liveSession=null;
        var vm=LabModel(root,p=>liveSession=LabSession(p,_=>new FakePlayer(),endpoint:endpoint),liveEndpoint:endpoint);
        try {
            await vm.InitializeAsync();
            Assert(vm.Ready&&liveSession!.Map.Cities.Single(c=>c.Id==moscow.Id)==moscow,"normal view-model startup loads the coordinate correction without user array edits");
        }finally{await vm.CloseAsync();}
    }
}

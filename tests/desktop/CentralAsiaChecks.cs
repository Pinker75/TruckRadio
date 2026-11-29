using System.IO;
using System.Text.Json.Nodes;
using TruckRadio.Data;
using TruckRadio.Desktop;
using TruckRadio.Domain;

internal static partial class Program
{
    private static async Task CentralAsiaChecks()
    {
        var frozen=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
        var package=frozen.WithTransmit(TransmitRadioAddition.Load(Path.Combine(root,TransmitRadioAddition.RelativePath),frozen));
        var preset=GeographyPreset.Load(Path.Combine(root,GeographyPreset.RelativePath),package);
        var kz=KazakhstanGeographyAddition.Load(Path.Combine(root,KazakhstanGeographyAddition.RelativePath),package);
        var kg=KyrgyzstanGeographyAddition.Load(Path.Combine(root,KyrgyzstanGeographyAddition.RelativePath),package);
        var before=kg.Apply(kz.Apply(package.CreateMap(preset.ProfileId,preset.ArrayIds)));
        var extra=CentralAsiaGeographyCorrection.Load(Path.Combine(root,CentralAsiaGeographyCorrection.RelativePath),package);
        var after=extra.Apply(before);
        bool Scope(CoverageCity c)=>c.RegionId is "ets2:region:tajikistan" or "ets2:region:turkmenistan" or "ets2:region:uzbekistan";
        Assert(before.Cities.Count==2119&&after.Cities.Count==2117,"only two small Central Asia settlements cease emitting");
        Assert(after.Cities.Where(c=>!Scope(c)).SequenceEqual(before.Cities.Where(c=>!Scope(c))),"all previously configured countries preserve exact city values and ordering");
        Assert(after.Regions.SequenceEqual(before.Regions)&&after.Stations.SequenceEqual(before.Stations)&&after.StreamKeys.SequenceEqual(before.StreamKeys)&&after.Favorites.SequenceEqual(before.Favorites),"country multipliers, station lists, stream identities and favorites unchanged");
        foreach(var city in before.Cities.Where(Scope)) {
            var actual=after.Cities.SingleOrDefault(c=>c.Id==city.Id);double radius=extra.OriginalRadii[city.Id];
            Assert(radius==0?actual is null:actual==city with{RelativeRadius=radius},"identity, position and noise preserved for "+city.GameName);
        }
        Assert(after.Cities.Single(c=>c.GameName=="dushanbe").RelativeRadius==1.6&&after.Cities.Single(c=>c.GameName=="ashgabat").RelativeRadius==1.6,"capitals follow population scale");
        Assert(after.Cities.Single(c=>c.GameName=="murghab").RelativeRadius==.5&&after.Cities.Single(c=>c.GameName=="koytendag").RelativeRadius==.5,"town population used instead of district totals");
        Assert(after.Cities.Single(c=>c.GameName=="jigarband").RelativeRadius==1.3&&after.Cities.Single(c=>c.GameName=="derbent").RegionId=="ets2:region:uzbekistan","approved unresolved Jigarband exception and Uzbek Derbent retained");
        Assert(after.Cities.Single(c=>c.GameName=="sharlavuk").RelativeRadius==1&&after.Cities.Single(c=>c.GameName=="kyrkkyz").RelativeRadius==1,"unverified namesakes and historic leads use neutral radius");
        Assert(!after.Cities.Any(c=>c.GameName is "yerbent" or "gyzylgaya"),"tiny settlements do not emit their own signal");
        Assert(extra.Apply(after).Cities.SequenceEqual(after.Cities),"radius correction is idempotent without duplicates");
        Assert(ReferenceEquals((extra with{Enabled=false}).Apply(before),before),"disabled correction restores original radii");
        var dushanbe=after.Cities.Single(c=>c.GameName=="dushanbe");
        foreach(var city in after.Cities.Where(Scope)) {
            var reception=CoverageCalculator.Evaluate(new(city.X,city.Z),[city],after.Regions,after.Stations);
            Assert(reception.AvailableStations.Any(s=>s.RegionId==city.RegionId),"country stations available at center "+city.GameName);
        }
        var former=before.Cities.Single(c=>c.GameName=="yerbent");
        var neighbor=CoverageCalculator.Evaluate(new(former.X,former.Z),[after.Cities.Single(c=>c.GameName=="ashgabat")],after.Regions,after.Stations);
        Assert(neighbor.NearestCity is not null,"zero center creates no forced silence for neighboring reception");
        var source=File.ReadAllText(Path.Combine(root,CentralAsiaGeographyCorrection.RelativePath));
        foreach(var mode in new[]{"snapshot","coordinate","region","duplicate","population","radius","hold","hold-radius"}) {
            var doc=JsonNode.Parse(source)!;var rows=doc["originalCities"]!.AsArray();var first=rows[0]!;
            if(mode=="snapshot")doc["snapshot"]="wrong";
            if(mode=="coordinate")first["x"]=0;
            if(mode=="region")first["regionId"]="ets2:region:russia";
            if(mode=="duplicate")rows[1]=first.DeepClone();
            if(mode=="population")first["population"]="unknown";
            if(mode=="radius")first["relativeRadius"]=2;
            if(mode=="hold")first["holdOriginalRadius"]=true;
            if(mode=="hold-radius")rows.Single(r=>r!["gameName"]!.GetValue<string>()=="jigarband")!["relativeRadius"]=2;
            var path=Path.Combine(lab,"invalid-central-asia-"+mode+".json");File.WriteAllText(path,doc.ToJsonString());
            bool rejected=false;try{CentralAsiaGeographyCorrection.Load(path,package);}catch(InvalidDataException){rejected=true;}
            Assert(rejected,"corrupt correction explicitly rejected: "+mode);
        }
        await using var session=LabSession(package,_=>new FakePlayer());
        await session.PrepareAsync(preset.ProfileId,preset.ArrayIds,addition:kz,kyrgyzstan:kg,centralAsia:extra);
        Assert(session.Map.Cities.SequenceEqual(after.Cities),"actual session prepares all five country corrections together");
    }
}

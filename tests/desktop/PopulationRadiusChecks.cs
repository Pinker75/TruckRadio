using System.IO;
using System.Text.Json.Nodes;
using TruckRadio.Data;
using TruckRadio.Domain;

internal static partial class Program
{
    private static void PopulationRadiusChecks()
    {
        foreach(var (population,expected) in new (long?,double)[]{
            (null,1),(-1,1),(0,0),(4999,0),(5000,.5),(19999,.5),(20000,.7),(99999,.7),
            (100000,.8),(499999,.8),(500000,1),(999999,1),(1000000,1.3),(5000000,1.3),(5000001,1.6)})
            Assert(PopulationRadius.CityMultiplier(population)==expected,"approved population threshold: "+population);
        var package=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
        var path=Path.Combine(lab,"population-fixture.json");
        string original=File.ReadAllText(Path.Combine(root,KazakhstanGeographyAddition.RelativePath));
        var loaded=KazakhstanGeographyAddition.Load(Path.Combine(root,KazakhstanGeographyAddition.RelativePath),package);
        Assert(loaded.Cities.Count==29&&!loaded.Cities.Any(c=>c.GameName=="zhaltyr"),"verified small settlement has no own emitting point");
        var collection=JsonNode.Parse(original)!;var zhaltyr=collection["cities"]!.AsArray().Single(c=>c!["gameName"]!.GetValue<string>()=="zhaltyr")!;
        var map=loaded.Apply(package.CreateMap("ets2:profile:quper-260",["ets2:array:cities"]));
        var nearby=CoverageCalculator.Evaluate(new(zhaltyr["x"]!.GetValue<double>(),zhaltyr["z"]!.GetValue<double>()),map.Cities,map.Regions,map.Stations);
        Assert(nearby.Regions.Any(r=>r.RegionId=="ets2:region:kazakhstan"&&r.Q<1),"small settlement still receives a neighboring Kazakhstan point");
        var preset=GeographyPreset.Load(Path.Combine(root,GeographyPreset.RelativePath),package);
        var frozen=package.CreateMap(preset.ProfileId,preset.ArrayIds);var corrected=loaded.Apply(frozen);
        var mukur=frozen.Cities.Single(c=>c.GameName=="mukur");
        Assert(loaded.OriginalRadii.Count==39&&loaded.OriginalRadii.Values.Count(r=>r==0)==7&&
            corrected.Cities.All(c=>c.Id!=mukur.Id),"all original records retained in policy; seven zero centers omitted from coverage");
        var neighboring=CoverageCalculator.Evaluate(new(mukur.X,mukur.Z),corrected.Cities,corrected.Regions,corrected.Stations);
        Assert(neighboring.Regions.Any(r=>r.RegionId=="ets2:region:kazakhstan"&&r.IsWithinCoverage),"Mukur has no own center but still receives a neighboring Kazakhstan center");
        foreach(string mode in new[]{"missing","null","text","negative"}) {
            var doc=JsonNode.Parse(original)!;var city=doc["cities"]![0]!.AsObject();
            if(mode=="missing")city.Remove("population");
            if(mode=="null")city["population"]=null;
            if(mode=="text")city["population"]="unknown";
            if(mode=="negative")city["population"]=-1;
            city["relativeRadius"]=1;File.WriteAllText(path,doc.ToJsonString());
            Assert(KazakhstanGeographyAddition.Load(path,package).Cities.Single(c=>c.GameName=="semey").RelativeRadius==1,"unknown population uses neutral multiplier: "+mode);
        }
        var wrong=JsonNode.Parse(original)!;wrong["cities"]![0]!["population"]=4999;wrong["cities"]![0]!["relativeRadius"]=1;
        File.WriteAllText(path,wrong.ToJsonString());bool rejected=false;
        try{KazakhstanGeographyAddition.Load(path,package);}catch(InvalidDataException){rejected=true;}
        Assert(rejected,"contradictory population and emitting radius are rejected");
        var local=JsonNode.Parse(File.ReadAllText(Path.Combine(root,TransmitRadioAddition.RelativePath)))!;
        local["cities"]![0]!["population"]=4999;local["cities"]![0]!["relativeRadius"]=0;
        File.WriteAllText(path,local.ToJsonString());
        Assert(TransmitRadioAddition.Load(path,package).Cities.Count==1,"population rule also removes a small Transmit center without deleting its neighbor");
    }
}

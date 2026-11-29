using System.Text.Json;
using TruckRadio.Data;
using TruckRadio.Audio;

if(args.Length is not (2 or 3 or 4))throw new ArgumentException("Specify package root, evidence directory and optional baseline package and rollout decisions.");
string root=Path.GetFullPath(args[0]),evidence=Path.GetFullPath(args[1]);
var catalog=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
var preset=GeographyPreset.Load(Path.Combine(root,GeographyPreset.RelativePath),catalog);
var japan=JapanGeographyCorrection.Load(Path.Combine(root,JapanGeographyCorrection.RelativePath),catalog);
catalog=CountryCatalogs.AttachIfPresent(root,catalog);
Require(catalog.HasCountries,"Country files loaded");
var map=japan.Apply(catalog.CreateMap(preset.ProfileId,preset.ArrayIds),catalog);
var counts=map.Cities.GroupBy(c=>c.RegionId).ToDictionary(g=>g.Key,g=>g.Count());
Require(counts["ets2:region:kazakhstan"]==61&&counts["ets2:region:kyrgyzstan"]==6,"Asian emitting centers preserved");
Require(map.Regions.All(r=>r.Id!="ets2:region:transmit-vologda"),"No separate Transmit coverage");
Require(catalog.Stations.Single(s=>s.Id==TransmitRadioAddition.StationId).RegionId=="ets2:region:russia","Transmit is an ordinary Russian station");
Require(map.Stations.Where(s=>s.RegionId=="ets2:region:russia").All(s=>s.CityIds is not null),"Russian station lists are city-specific");
var rollout=args.Length==4?WorldReleaseChecks.Run(catalog,map,args[2],args[3]):
    args.Length==3?InventoryReleaseChecks.Run(root,catalog,map,args[2]):null;
using var noise=OriginalRadioNoise.Load(Path.Combine(root,"data/audio/local-radio"));
await using(var audio=new AudioService(Path.Combine(root,"audio/vlc"),Path.Combine(root,"audio/audio-min-manifest.json"),_=>null)) {
    Require(audio.LastFailure is null,"Packaged decoder initializes without playback");
}
Directory.CreateDirectory(evidence);
var result=new {passed=true,centers=map.Cities.Count,counts,stations=catalog.Stations.Count,rollout,physicalAudio=false,liveGame=false,playerLaunched=false};
File.WriteAllText(Path.Combine(evidence,"package-data.json"),JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine(JsonSerializer.Serialize(result));
static void Require(bool condition,string message) {if(!condition)throw new InvalidDataException(message);}

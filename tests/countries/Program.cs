using System.Text.Json.Nodes;
using TruckRadio.Data;
using TruckRadio.Domain;
using TruckRadio.Application;

string root=Path.GetFullPath(args.Single());
var package=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
var preset=GeographyPreset.Load(Path.Combine(root,GeographyPreset.RelativePath),package);
var fixture=Path.Combine(root,"lab/countries","csharp-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(fixture);
foreach(var path in Directory.GetFiles(Path.Combine(root,CountryCatalogs.RelativePath),"*.json"))File.Copy(path,Path.Combine(fixture,Path.GetFileName(path)));
var before=package.WithCountries(CountryCatalogs.Load(fixture,package)).CreateMap(preset.ProfileId,preset.ArrayIds);
string file=Path.Combine(fixture,"kazakhstan.json");
var document=JsonNode.Parse(File.ReadAllText(file))!;
var city=document["cities"]![0]!.DeepClone();
city["id"]="city:future:test";city["gameName"]="future_city";city["operation"]="add";city["population"]=12000;
document["cities"]!.AsArray().Add(city);File.WriteAllText(file,document.ToJsonString());
var after=package.WithCountries(CountryCatalogs.Load(fixture,package)).CreateMap(preset.ProfileId,preset.ArrayIds);
Require(after.Cities.Count==before.Cities.Count+1&&after.Cities.Single(c=>c.Id=="city:future:test").RelativeRadius==.5,"data-only addition");
city["specialObject"]=true;File.WriteAllText(file,document.ToJsonString());
var zero=package.WithCountries(CountryCatalogs.Load(fixture,package)).CreateMap(preset.ProfileId,preset.ArrayIds);
Require(zero.Cities.All(c=>c.Id!="city:future:test"),"special object does not emit");
city["specialObject"]=false;city["population"]=null;city["populationUpperBound"]=4999;
File.WriteAllText(file,document.ToJsonString());
var bounded=package.WithCountries(CountryCatalogs.Load(fixture,package)).CreateMap(preset.ProfileId,preset.ArrayIds);
Require(bounded.Cities.All(c=>c.Id!="city:future:test"),"a proven population below the threshold has no center");
city["populationUpperBound"]=5000;File.WriteAllText(file,document.ToJsonString());
try {CountryCatalogs.Load(fixture,package);throw new Exception("inconclusive upper bound accepted");}catch(InvalidDataException error) {Require(error.Message.Contains("city:future:test"),"actionable upper-bound error");}
city.AsObject().Remove("populationUpperBound");
city["stationIds"]=new JsonArray(JsonValue.Create("missing:station"));File.WriteAllText(file,document.ToJsonString());
try {CountryCatalogs.Load(fixture,package);throw new Exception("unknown station accepted");}catch(InvalidDataException error) {Require(error.Message.Contains("kazakhstan.json")&&error.Message.Contains("city:future:test"),"actionable error");}
var result=CoverageCalculator.Evaluate(new(0,0),[new("a","a","region",0,0),new("b","b","region",1000,0)],
    [new("region")],[new("sa","region",true,null,["a"]),new("sb","region",true,null,["b"])]);
Require(result.AvailableStations.Select(s=>s.Id).SequenceEqual(["sa","sb"]),"overlapping city lists are combined");
Require(result.ForStation(result.AvailableStations.Single(s=>s.Id=="sb"))!.Distance==1000,"each station uses its own center");
int overlapChecks=0;
foreach(string country in new[]{"russia","kazakhstan","test-country"}) {
    string region="ets2:region:"+country;
    CoverageCity[] centers=[new("ca","town_a",region,0,0),new("cb","town_b",region,10000,0,2)];
    RadioCandidate[] stations=[new("sa",region,true,null,["ca"]),new("sb",region,true,null,["cb"])];
    var map=new RadioMap("ets2:profile:quper-260",centers,[new(region)],stations);
    var overlap=CoverageCalculator.Evaluate(new(4000,0),map.Cities,map.Regions,map.Stations);
    Require(overlap.AvailableStations.Count==2,"both stations remain available in "+country);
    Require(Math.Abs(overlap.ForStation(stations[0])!.Q-4000.0/7500)<1e-12,"station A signal in "+country);
    Require(Math.Abs(overlap.ForStation(stations[1])!.Q-6000.0/15000)<1e-12,"station B signal in "+country);
    var coordinator=new RadioCoordinator(map,_=>0);long tick=0;
    CoordinatorSnapshot Frame(double x)
    {
        tick += 250;
        return coordinator.Dispatch(tick,new Frames([new("ets2","1.61",1,"overlap","test",tick,tick,true,false,true,x,0)]));
    }
    Frame(4000);Frame(4000);Frame(4000);
    coordinator.Dispatch(++tick,new SelectManual("sa"));
    var state=Frame(4000);
    Require(state.Q is double q&&Math.Abs(q-4000.0/7500)<1e-12,"audio follows selected station in "+country);
    coordinator.Dispatch(++tick,new Stop());coordinator.Dispatch(++tick,new SetAuto());
    state=coordinator.Dispatch(++tick,new Play());
    Require(state.StationId=="sb","Auto ranks stations by own signal in "+country);
    coordinator=new RadioCoordinator(map,_=>0);tick=0;
    Frame(0);Frame(0);Frame(0);coordinator.Dispatch(++tick,new SetAuto());
    state=coordinator.Dispatch(++tick,new Play());
    Require(state.StationId=="sa","initial Auto station in "+country);
    coordinator.Dispatch(++tick,new AudioFeedback(state.Generation,AudioFeedbackKind.Playing));
    state=Frame(4000);
    Require(state.StationId=="sa"&&state.Q is double heldQ&&Math.Abs(heldQ-4000.0/7500)<1e-12,"stronger neighboring city does not relabel held station signal in "+country);
    state=Frame(5000);
    Require(state.StationId=="sa","improvement must persist in "+country);
    for(int i=0;i<12;i++)state=Frame(5000);
    Require(state.StationId=="sb","real signal improvement switches between cities of same region in "+country);
    var outside=CoverageCalculator.Evaluate(new(8500,0),map.Cities,map.Regions,map.Stations);
    Require(outside.AvailableStations.All(s=>s.Id!="sa"),"departed city does not borrow neighboring signal in "+country);
    overlapChecks+=9;
}
var piMap=package.WithCountries(CountryCatalogs.Load(Path.Combine(root,CountryCatalogs.RelativePath),package)).CreateMap(preset.ProfileId,preset.ArrayIds);
var pi=package.WithCountries(CountryCatalogs.Load(Path.Combine(root,CountryCatalogs.RelativePath),package)).Stations.Single(s=>s.Name=="ПИ FM");
var crossing=CoverageCalculator.Evaluate(new(129734.20899217496,-7585.694790707853),piMap.Cities,piMap.Regions,piMap.Stations);
var piCandidate=piMap.Stations.Single(s=>s.Id==pi.Id);
Require(crossing.AvailableStations.Any(s=>s.Id==pi.Id),"PI FM remains available at reported crossing");
double piQ=crossing.ForStation(piCandidate)!.Q;
Require(Math.Abs(100*(1-Math.Clamp(piQ*piQ-.15,0,1))-80.90777681340604)<1e-8,"PI FM retains its own 81 percent signal");
Console.WriteLine($"Overlap checks passed: {overlapChecks} across three country codes; PI FM 81 percent regression passed.");
int boundaryChecks=0;
foreach(string country in new[]{"russia","kazakhstan","test-country"})
foreach(double noise in new[]{.85,1,1.5})
foreach(bool assigned in new[]{true,false}) {
    string region="ets2:region:"+country;
    CoverageCity[] centers=[new("edge","edge",region,0,0,1,noise)];
    RadioCandidate[] stations=[new("edge-station",region,true,null,assigned?["edge"]:null)];
    double boundary=7500*Math.Sqrt(1.15)/noise;
    CoverageResult At(double ratio)=>CoverageCalculator.Evaluate(new(boundary*ratio,0),centers,[new(region)],stations);
    var entering=At(.99999);var leaving=At(1.00001);
    Require(entering.AvailableStations.Count==1,"station visible immediately inside signal edge");
    Require(ReceptionCalculator.Signal(entering.ForStation(stations[0])!.Q) is >0 and <.0001,"entry signal starts near zero");
    Require(leaving.AvailableStations.Count==0&&ReceptionCalculator.Signal(leaving.ForStation(stations[0])!.Q)==0,"no station beyond zero signal");
    Require(ReceptionCalculator.Signal(At(.99).ForStation(stations[0])!.Q)>ReceptionCalculator.Signal(entering.ForStation(stations[0])!.Q),"signal rises continuously inward");
    boundaryChecks+=4;
}
var velsk=piMap.Cities.Single(c=>c.GameName=="velsk");
RadioCandidate[] velskOnly=[new("velsk-only",velsk.RegionId,true,null,[velsk.Id])];
double velskEdge=7500*1.1*velsk.RelativeRadius*Math.Sqrt(1.15)/velsk.RelativeWhitenoise;
var velskEntry=CoverageCalculator.Evaluate(new(velsk.X+velskEdge*.99999,velsk.Z),[velsk],[new(velsk.RegionId,1.1)],velskOnly);
Require(velskEntry.AvailableStations.Count==1&&ReceptionCalculator.Signal(velskEntry.ForStation(velskOnly[0])!.Q)*100<.01,"Velsk stations appear near zero rather than 43 percent");
Console.WriteLine($"Signal boundary checks passed: {boundaryChecks}; Velsk near-zero entry passed.");
foreach(bool assigned in new[]{true,false}) {
    CoverageCity[] centers=[new("limited-city","limited-city","limited",0,0,2,.85)];
    RadioCandidate[] stations=[new("limited-station","limited",true,.4,assigned?["limited-city"]:null)];
    var inside=CoverageCalculator.Evaluate(new(2999.97,0),centers,[new("limited")],stations);
    var outside=CoverageCalculator.Evaluate(new(3000.03,0),centers,[new("limited")],stations);
    Require(inside.AvailableStations.Count==1&&ReceptionCalculator.Signal(inside.ForStation(stations[0])!.Q) is >0 and <.0001,"explicit station range fades to near zero");
    Require(outside.AvailableStations.Count==0,"explicit station range remains finite");
}
Console.WriteLine("Country checks passed: add city, special object, reject unknown station, city station lists.");
static void Require(bool condition,string name) {if(!condition)throw new Exception(name);}

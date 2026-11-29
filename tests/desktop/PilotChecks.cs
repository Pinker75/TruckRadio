using TruckRadio.Application;
using TruckRadio.Desktop;
using TruckRadio.Telemetry;
using TruckRadio.Domain;

internal static partial class Program
{
    private static async Task PilotChecks()
    {
        var endpoint=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);
        using var writer=new LabPublisher(endpoint);
        var fake=new FakePlayer();RadioSession? session=null;bool alive=true;
        var vm=LabModel(root,p=>session=LabSession(p,_=>fake,endpoint:endpoint,sourceAvailable:()=>alive),liveEndpoint:endpoint);
        try {
            await vm.InitializeAsync();
            Assert(vm.Ready&&vm.Current is {Mode:SelectionMode.Manual,PlayRequested:false,Playback:PlaybackState.Stopped}&&fake.Actions.Count==0,"pilot starts Manual/Stop without opening audio or fabricating game frames");
            Assert(session!.Map.Cities.Count==2117&&vm.ArrayText.Split(',').Length==53&&vm.Geography.Contains("Расширенная радиогеография")&&vm.Profile.Id=="ets2:profile:quper-260"&&!vm.ReplayCommand.CanExecute(null),"pilot loads the approved expanded preset by default and disables replay");
            var city=session!.Map.Cities.First(c=>session.Map.Stations.Any(s=>s.Playable&&s.RegionId==c.RegionId));
            for(int i=1;i<=2;i++){writer.Publish(i,city.X,city.Z);await vm.TickAsync();}
            Assert(vm.Current!.Connection!=ConnectionState.Driving,"pilot waits for three fresh coherent game frames");
            writer.Publish(3,city.X,city.Z);await vm.TickAsync();
            Assert(vm.Current!.Connection==ConnectionState.Driving&&vm.Source.StartsWith("ETS2 · Движение")&&vm.Source.Contains(city.GameName),"live mapping reaches WPF with real coordinates and nearest known zone");
            bool rejected=false;try {await session.ReplayAsync(new(0,0));}catch(InvalidOperationException){rejected=true;}
            Assert(rejected,"a synthetic route cannot replace the pinned live session");
            vm.AutoCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(vm.Current is {Mode:SelectionMode.Auto,PlayRequested:false}&&!fake.Actions.Any(a=>a.Kind==AudioActionKind.Play),"choosing Auto alone does not start the pilot audio");
            vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(fake.Actions.Any(a=>a.Kind==AudioActionKind.Play)&&vm.Current!.StationId is not null,"Auto selects a station from live position through the existing coordinator");
            writer.Publish(4,city.X+15,city.Z);await vm.TickAsync();
            Assert(session.LastTelemetry?.Frame?.X==city.X+15,"position updates reach the desktop without recording a route");
            writer.Publish(5,city.X,city.Z,flags:7);await vm.TickAsync();
            Assert(vm.Current!.Connection==ConnectionState.Paused&&vm.Source.Contains("Пауза"),"game pause is visible and removes Auto driving eligibility");
            for(int i=6;i<=8;i++){writer.Publish(i,city.X,city.Z);await vm.TickAsync();}
            Assert(vm.Current!.Connection==ConnectionState.Driving,"resume requires three new live frames");
            await Task.Delay(3200);await vm.TickAsync();
            Assert(vm.Current!.Connection==ConnectionState.Stale&&vm.Source.Contains("устарели"),"duplicate mapping data earns no freshness and becomes stale");
            vm.StopCommand.Execute(null);await Until(()=>!vm.Busy);int plays=fake.Actions.Count(a=>a.Kind==AudioActionKind.Play);
            for(int i=9;i<=11;i++){writer.Publish(i,city.X,city.Z);await vm.TickAsync();}
            Assert(vm.Current is {Connection:ConnectionState.Driving,PlayRequested:false}&&fake.Actions.Count(a=>a.Kind==AudioActionKind.Play)==plays,"fresh game data cannot restart audio after Stop");
            var otherEndpoint=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);
            using(var other=new LabPublisher(otherEndpoint)) {
                other.Publish(100,99999,99999);await vm.TickAsync();
                Assert(session.LastTelemetry?.Frame?.SessionId!=otherEndpoint.Session.ToString("N"),"a new session cannot silently replace the approved endpoint");
            }
            alive=false;writer.Publish(12,city.X,city.Z);await vm.TickAsync();
            Assert(vm.Current!.Connection==ConnectionState.Disconnected&&session.LastTelemetry?.Frame is null,"process exit invalidates even a still-readable mapping");
            alive=true;writer.Publish(13,flags:8);await vm.TickAsync();
            Assert(vm.Current!.Connection==ConnectionState.Disconnected,"bridge shutdown reaches desktop as disconnected");
        } finally {await vm.CloseAsync();}
        Assert(fake.Disposals==1,"pilot close disposes its player once");
        var configured=LabModel(root,p=>LabSession(p,_=>new FakePlayer(),endpoint:endpoint),liveEndpoint:endpoint,liveArrays:["cities","cities_beyond"]);
        try {
            await configured.InitializeAsync();
            Assert(configured.Ready&&configured.ArrayText=="cities,cities_beyond"&&configured.Current is {PlayRequested:false,Playback:PlaybackState.Stopped},"pilot accepts explicit approved geography on relaunch and still starts without audio");
        }finally{await configured.CloseAsync();}
        SaveNew("pilot-tests.json",new {passed=true,physicalAudio=false,liveGame=false,readerMode="read-only",source="own laboratory mapping"});
    }
}

using System.IO;
using TruckRadio.Application;
using TruckRadio.Desktop;
using TruckRadio.Telemetry;

internal static partial class Program
{
    private static async Task GameWaitChecks()
    {
        Directory.CreateDirectory(lab);
        var first=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);
        var second=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);
        string Line(TelemetryEndpoint e)=>$@"Local\TruckRadio.Telemetry.v1.ets2.{e.WriterPid}.{e.Session:N}";
        Assert(GameDiscovery.Parse(Line(first),first.WriterPid)?.Session==first.Session,"discovery extracts only the current game PID and session");
        Assert(GameDiscovery.Parse(Line(first),first.WriterPid+1) is null,"another process cannot supply an endpoint");
        Assert(GameDiscovery.Parse(Line(first)+"\n"+Line(second),first.WriterPid) is null,"ambiguous session log is rejected");
        Assert(GameDiscovery.Parse(Line(first)+"\n"+Line(first),first.WriterPid)?.Session==first.Session,"repeated identical endpoint is unambiguous");
        Assert(GameDiscovery.Parse($@"Local\TruckRadio.Telemetry.v1.ets2.{first.WriterPid}.{new string('0',32)}",first.WriterPid) is null,"empty session is rejected");
        GameConnection? current=null;bool alive=true;
        var players=new List<FakePlayer>();RadioSession? session=null;
        GameConnection? Discover()=>current;
        var settings=new DesktopSettingsStore(Path.Combine(lab,"preferences"));
        var vm=new RadioViewModel(root,p=>session=LabSession(p,_=>{var player=new FakePlayer();players.Add(player);return player;},discover:Discover),settings,autoConnect:true,discovery:Discover);
        using var one=new LabPublisher(first);using var two=new LabPublisher(second);
        try {
            await vm.InitializeAsync();await vm.TickAsync();
            Assert(vm.Ready&&vm.Visible.Count==0&&vm.SignalTarget is null&&players.Count==0&&!vm.Current!.PlayRequested,"player opens before game without coordinates or audio");
            Assert(session!.Map.Cities.Count==2117&&!vm.ReplayCommand.CanExecute(null),"waiting player loads approved geography and rejects replay");
            var city=session.Map.Cities.First(c=>c.RegionId=="ets2:region:france");
            current=new(first,()=>alive);
            for(int i=1;i<=2;i++){one.Publish(i,city.X,city.Z);await vm.TickAsync();}
            Assert(vm.Current!.Connection!=ConnectionState.Driving,"first attachment still requires three fresh frames");
            one.Publish(3,city.X,city.Z);await vm.TickAsync();
            Assert(vm.Current!.Connection==ConnectionState.Driving&&vm.Visible.Count>0&&players.Count==0,"game appearance connects without starting sound");
            vm.Selected=vm.Visible.First(s=>s.Entry.RegionId==city.RegionId);vm.FavoriteRowCommand.Execute(vm.Selected);await Until(()=>!vm.Busy);vm.Volume=23;await Until(()=>!vm.Busy);
            var favorite=vm.FavoriteStationIds.Single();
            vm.AutoCommand.Execute(null);await Until(()=>!vm.Busy);vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(players.Count==1&&vm.Current!.PlayRequested,"explicit Play starts the connected session");
            alive=false;one.Publish(4,city.X,city.Z);await vm.TickAsync();
            Assert(vm.Current is {Connection:ConnectionState.Disconnected,PlayRequested:false}&&vm.Visible.Count==0&&vm.SignalTarget is null&&session.Position is null,"game exit stops playback and clears availability and signal");
            Assert(players[0].Disposals==1,"game exit releases the old audio player once");
            alive=true;current=new(second,()=>alive);
            for(int i=1;i<=2;i++){two.Publish(i,city.X,city.Z);one.Publish(i+10,999999,999999);await vm.TickAsync();}
            Assert(vm.Current!.Connection!=ConnectionState.Driving,"replacement session cannot reuse previous position gate");
            two.Publish(3,city.X,city.Z);await vm.TickAsync();
            Assert(vm.Current is {Connection:ConnectionState.Driving,Mode:SelectionMode.Auto,PlayRequested:false}&&session.LastTelemetry!.Frame!.SessionId==second.Session.ToString("N")&&players.Count==1,"new session reconnects in the same player without old frames or automatic audio");
            Assert(vm.Volume==23&&vm.FavoriteStationIds.Contains(favorite),"reconnection preserves volume and multiple-favorite storage");
            vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(players.Count==2&&vm.Current!.PlayRequested,"Play after reconnection creates a fresh audio player");
            current=null;await vm.TickAsync();await vm.TickAsync();
            Assert(players[1].Disposals==1&&!vm.Current!.PlayRequested,"repeated waiting ticks do not restart or repeatedly dispose audio");
            bool rejected=false;try{await session.ReplayAsync(new(0,0));}catch(InvalidOperationException){rejected=true;}
            Assert(rejected,"waiting live mode cannot accept synthetic frames");
        }finally{await vm.CloseAsync();}
        SaveNew("gamewait-results.json",new{passed=true,checks,liveGame=false,physicalAudio=false});
    }
}

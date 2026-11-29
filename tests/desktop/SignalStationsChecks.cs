using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Data;
using TruckRadio.Desktop;
using TruckRadio.Domain;
using TruckRadio.Telemetry;

internal static partial class Program
{
    private static async Task SignalStationsChecks()
    {
        Directory.CreateDirectory(lab);
        foreach(var (q,value) in new[]{(0d,100d),(.3,100d),(.5,90d),(.8,51d),(1d,15d),(1.1,0d)})
            Assert(Math.Abs(StationReception.Percent(q)-value)<1e-9,"signal calibration "+q);
        double previous=100;bool monotonic=true;for(int i=0;i<=2000;i++){double next=StationReception.Percent(i/1000d);monotonic&=next<=previous&&next is >=0 and <=100;previous=next;}Assert(monotonic,"signal curve is monotonic and bounded");
        foreach(double invalid in new[]{-1,double.NaN,double.PositiveInfinity}){bool rejected=false;try{StationReception.Percent(invalid);}catch(ArgumentOutOfRangeException){rejected=true;}Assert(rejected,"invalid q rejected");}
        var coverage=CoverageCalculator.Evaluate(new(1000,0),[new("a","a","r",0,0)],[new("r")],[new("normal","r"),new("limited","r",true,.1)]);
        Assert(StationReception.Eligible(coverage).SetEquals(["normal"]),"station-specific distance limit retained by consumer availability");
        coverage=CoverageCalculator.Evaluate(new(100000,0),[new("a","a","r",0,0)],[new("r")],[new("normal","r")]);
        Assert(StationReception.Eligible(coverage).Count==0,"nearest-zone fallback with full geographic noise is not advertised as receivable");
        var package=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));var french=package.Stations.Where(s=>s.Playable&&s.RegionId=="ets2:region:france").Take(3).ToArray();var remote=package.Stations.First(s=>s.Playable&&s.RegionId=="ets2:region:japan");
        var prefs=new FavoriteStationsStore(Path.Combine(lab,"atomic"));
        Assert(prefs.Load([french[0].Id]).Ids.SetEquals([french[0].Id])&&!File.Exists(prefs.FilePath),"legacy regional preference migrates without inventing new favorites");
        prefs.Save([french[0].Id]);prefs.Save([french[0].Id,french[1].Id]);
        Assert(prefs.Load([]).Ids.SetEquals([french[0].Id,french[1].Id]),"two favorites in one region persist");
        byte[] good=File.ReadAllBytes(prefs.FilePath);prefs.BeforePublish=()=>throw new IOException("controlled interruption");bool stopped=false;
        try{prefs.Save([remote.Id]);}catch(IOException){stopped=true;}prefs.BeforePublish=null;
        Assert(stopped&&File.ReadAllBytes(prefs.FilePath).SequenceEqual(good),"interrupted favorite publication preserves primary");
        File.WriteAllText(prefs.FilePath,"{");Assert(prefs.Load([]).Ids.SetEquals([french[0].Id]),"corrupt primary restores last known good favorites");
        File.WriteAllText(prefs.BackupPath,"{");Assert(prefs.Load([remote.Id]).Ids.SetEquals([remote.Id])&&prefs.Load([remote.Id]).Notice.Length>0,"corrupt copies retain legacy preference with a notice");

        var settings=new DesktopSettingsStore(Path.Combine(lab,"consumer-preferences"));
        new FavoriteStationsStore(Path.GetDirectoryName(settings.FilePath)!).Save([remote.Id]);
        var endpoint=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);using var writer=new LabPublisher(endpoint);var fake=new FakePlayer();RadioSession? session=null;long now=0,sample=0;int factories=0;
        var vm=new RadioViewModel(root,p=>session=LabSession(p,_=>{factories++;return fake;},endpoint:endpoint,milliseconds:()=>now),settings,liveEndpoint:endpoint);
        try {
            await vm.InitializeAsync();Assert(vm.Ready&&vm.Visible.Count==0&&!vm.HasSignal&&factories==0,"consumer startup advertises no stations or signal without coordinates");
            vm.Selected=new(remote,true);vm.TuneCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(!vm.PlayCommand.CanExecute(null)&&factories==0&&!vm.Current!.PlayRequested,"direct manual selection cannot bypass missing geography");
            var city=session!.Map.Cities.First(c=>c.RegionId=="ets2:region:france");
            async Task Frame(double x,double z,uint flags=5){now+=100;writer.Publish(++sample,x,z,flags);await vm.TickAsync();}
            async Task Drive(CoverageCity point){for(int i=0;i<3;i++)await Frame(point.X,point.Z);}
            await Drive(city);
            Assert(vm.Visible.Count>=2&&vm.Visible.All(r=>r.Signal>0)&&vm.Visible.All(r=>r.Entry.Id!=remote.Id),"fresh location exposes receivable stations and hides distant saved favorite");
            vm.NextCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(vm.Selected?.Entry.RegionId==city.RegionId&&!vm.Current!.PlayRequested&&vm.SignalTarget==100,"regional navigation selects local pending station without sound and with current q");
            foreach(var station in french.Take(2)){vm.FavoriteRowCommand.Execute(new StationRow(station,false));await Until(()=>!vm.Busy);}
            Assert(vm.FavoriteStationIds.IsSupersetOf([french[0].Id,french[1].Id,remote.Id]),"multiple local favorites preserve distant saved favorite");
            vm.Filter="Избранные";await vm.FilterAsync(false);
            Assert(vm.Visible.Select(r=>r.Entry.Id).ToHashSet().SetEquals(french.Take(2).Select(s=>s.Id)),"favorites filter remains constrained to local availability");
            vm.Selected=new(french[0],true);await Frame(city.X,city.Z,7);
            Assert(vm.Current!.Connection==ConnectionState.Paused&&vm.HasSignal&&vm.Visible.Count==2,"paused fresh position retains marked reception instead of false zero");
            now+=4000;await vm.TickAsync();
            Assert(vm.Current!.Connection==ConnectionState.Stale&&!vm.HasSignal&&vm.Visible.Count==0&&!vm.PlayCommand.CanExecute(null),"stale position removes availability and shows unknown signal");
            await Drive(city);vm.AutoCommand.Execute(null);await Until(()=>!vm.Busy);vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(vm.Current!.StationId==french[0].Id,"Auto initial choice prefers first available favorite in original order");
            fake.Feedback.Enqueue(new(vm.Current.Generation,AudioFeedbackKind.Failed));await Frame(city.X,city.Z);
            Assert(vm.Current!.StationId==french[1].Id,"Auto recovery tries second favorite before ordinary stations");
            fake.Feedback.Enqueue(new(vm.Current.Generation,AudioFeedbackKind.Playing));await Frame(city.X,city.Z);
            long generation=vm.Current!.Generation;int plays=fake.Actions.Count(a=>a.Kind==AudioActionKind.Play);
            vm.FavoriteRowCommand.Execute(new StationRow(french[0],true));await Until(()=>!vm.Busy);
            Assert(vm.Current!.Generation==generation&&plays==fake.Actions.Count(a=>a.Kind==AudioActionKind.Play),"favorite toggle cannot interrupt an already playing stream");
            for(int i=0;i<3;i++)await Frame(2_000_000,2_000_000);
            Assert(vm.Visible.Count==0&&vm.SignalTarget==0&&!vm.NextCommand.CanExecute(null),"full geographic noise gives zero signal and no consumer station choices");
            plays=fake.Actions.Count(a=>a.Kind==AudioActionKind.Play);vm.Selected=new(french[0],false);vm.TuneCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(plays==fake.Actions.Count(a=>a.Kind==AudioActionKind.Play),"out-of-zone manual command cannot start an address");
            vm.StopCommand.Execute(null);await Until(()=>!vm.Busy);
        }finally{await vm.CloseAsync();}
        Assert(new FavoriteStationsStore(Path.GetDirectoryName(settings.FilePath)!).Load([]).Ids.SetEquals([french[1].Id,remote.Id]),"final multi-favorites survive close independently of the current region");
        var reloaded=new RadioViewModel(root,p=>LabSession(p,_=>new FakePlayer(),endpoint:endpoint),settings,liveEndpoint:endpoint);
        try{await reloaded.InitializeAsync();Assert(reloaded.FavoriteStationIds.SetEquals([french[1].Id,remote.Id])&&reloaded.Visible.Count==0&&!reloaded.Current!.PlayRequested,"consumer relaunch retains favorites but no fabricated availability or playback");}finally{await reloaded.CloseAsync();}
        SaveNew("signal-stations-results.json",new{passed=true,checks,physicalAudio=false,liveGame=false});
    }

    private static async Task SignalStationsVisual(Uri origin)
    {
        Directory.CreateDirectory(lab);var endpoint=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);using var writer=new LabPublisher(endpoint);
        var sink=new SilentSink();MixedAudioPlayer? player=null;RadioSession? session=null;
        var settings=new DesktopSettingsStore(Path.Combine(lab,"preferences"));
        var vm=new RadioViewModel(root,p=>session=LabSession(p,_=>player=new MixedAudioPlayer(Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2"),Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json"),_=>new(new Uri(origin,"/tone/low"),AudioFormat.Mp3),origin,sink),endpoint:endpoint),settings,liveEndpoint:endpoint);
        var window=new MainWindow{DataContext=vm,ShowActivated=false};long sample=0;
        try {
            window.Show();await vm.InitializeAsync();
            Assert(window.Width<=440&&window.Height<=480&&window.Content is Viewbox,"smaller main player keeps all controls without scrolling");
            var city=session!.Map.Cities.First(c=>c.RegionId=="ets2:region:france");
            async Task Frame(){writer.Publish(++sample,city.X,city.Z);await vm.TickAsync();await Task.Delay(20);}
            for(int i=0;i<5;i++)await Frame();vm.Selected=vm.Visible.First(r=>r.Entry.RegionId==city.RegionId);
            var meter=(SmoothSignalBar)window.FindName("SignalBar");await Task.Delay(500);
            Console.WriteLine($"Gauge: target={vm.SignalTarget}, bound={meter.Target}, value={meter.Value}, maximum={meter.Maximum}, connection={vm.Current?.Connection}, position={session.Position}");
            Assert(Math.Abs(meter.Value-100)<.1,"actual reception gauge reaches target");
            var panel=window.OpenPanel(PlayerPanel.Catalog);
            foreach(var row in vm.Visible.Where(r=>r.Entry.RegionId==city.RegionId).Take(2).ToArray()){vm.FavoriteRowCommand.Execute(row);await Until(()=>!vm.Busy);}
            var preferences=window.OpenPanel(PlayerPanel.Settings);var shortcuts=window.OpenPanel(PlayerPanel.Shortcuts);
            await Task.Delay(80);SaveWindow(window,"compact-Dark.png");SaveWindow(panel,"stations-Dark.png");SaveWindow(preferences,"settings-Dark.png");SaveWindow(shortcuts,"shortcuts-Dark.png");
            Assert(panel.Width<=700&&shortcuts.Width<=620&&preferences.Height<=360,"station, key and settings windows use compact sizes");
            vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);
            var watch=Stopwatch.StartNew();while(vm.Current?.Playback!=PlaybackState.Playing||player?.Capture is not{Frames:>12000}){if(watch.ElapsedMilliseconds>15000)throw new TimeoutException("PCM startup");await Frame();await Task.Delay(50);}
            long generation=vm.Current!.Generation;double volume=vm.Volume;long before=sink.Frames;
            var animated=new SmoothSignalBar{Style=(Style)System.Windows.Application.Current.FindResource("SignalMeter"),Width=200,Target=0};
            var probe=new PlayerWindow{Title="Проверка плавности",Width=300,Height=110,Content=animated,Style=(Style)System.Windows.Application.Current.FindResource(typeof(Window)),ShowActivated=false};
            try {
                probe.Show();animated.Target=100;await Task.Delay(120);double intermediate=animated.Value;
                Assert(intermediate>1&&intermediate<99,"signal animation has intermediate values instead of a jump");
                animated.Target=20;await Task.Delay(25);Assert(animated.Value>20&&animated.Value<intermediate+2,"retargeted animation continues from current displayed value");
                await Task.Delay(500);Assert(Math.Abs(animated.Value-20)<.1,"signal settles at exact new target");
                animated.Target=null;Assert(animated.Value==0,"unknown target cancels obsolete animation");
            }finally{probe.Close();}
            for(int i=0;i<3;i++)await Frame();
            Assert(vm.Current!.Generation==generation&&vm.Volume==volume&&sink.Frames>before&&player!.Status.StartedSessions==1,"display animation and compact windows do not alter PCM generation, volume or decoder");
            vm.StopCommand.Execute(null);await Until(()=>!vm.Busy);
            window.Close();await Until(()=>!window.IsVisible);Assert(sink.Disposals==1&&window.AuxiliaryWindows.Count==0,"new settings and stations close with player and release output once");
        }finally{await vm.CloseAsync();if(window.IsVisible)window.Close();}
        SaveNew("signal-visual-results.json",new{passed=true,checks,physicalAudio=false,liveGame=false});
    }
}

using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Data;
using TruckRadio.Desktop;

internal static partial class Program
{
    private static async Task StabilityQuick(Uri origin)
    {
        var primary=new PixelRect(0,0,1920,1040);var left=new PixelRect(-1920,0,0,1040);var above=new PixelRect(0,-1080,1920,0);
        foreach(var area in new[]{primary,left,above,new PixelRect(0,0,960,520)}) {
            var desired=new PixelRect(area.Left+20,area.Top+20,area.Left+1120,area.Top+1000);
            var fit=DesktopEnvironment.Fit(desired,[area]);
            Assert(fit.Left>=area.Left&&fit.Top>=area.Top&&fit.Right<=area.Right&&fit.Bottom<=area.Bottom,"window fits physical work area including negative coordinates "+area.Left+","+area.Top);
        }
        var kept=new PixelRect(-1800,100,-800,1000);
        Assert(DesktopEnvironment.Fit(kept,[primary,left])==kept,"window stays on its existing visible secondary monitor");
        var moved=DesktopEnvironment.Fit(kept,[primary]);Assert(moved.Left==0&&moved.Right<=primary.Right,"removed secondary monitor moves window into surviving work area");
        Assert(DesktopEnvironment.CenterVisible(new(-8,-8,1928,1048),[primary])&&!DesktopEnvironment.CenterVisible(new(1912,-8,3848,1048),[primary]),"maximized frame-border overlap does not hide a removed-monitor window");
        var created=new List<FakePlayer>();var vm=LabModel(root,p=>LabSession(p,_=> {var player=new FakePlayer();created.Add(player);return player;}));
        await vm.InitializeAsync();vm.Selected=vm.Visible[0];
        for(int i=0;i<20;i++) {
            vm.TuneCommand.Execute(null);await Until(()=>!vm.Busy);var old=created[^1];
            await vm.HandleEnvironmentAsync(EnvironmentInterruption.Suspend);
            Assert(vm.Current is {Playback:PlaybackState.Stopped,PlayRequested:false}&&!vm.PlayCommand.CanExecute(null)&&old.Disposals==1,"simulated suspend stops and releases owned player cycle "+i);
            await vm.HandleEnvironmentAsync(EnvironmentInterruption.Resume);await vm.TickAsync();
            Assert(vm.Current is {Playback:PlaybackState.Stopped,PlayRequested:false}&&vm.PlayCommand.CanExecute(null),"simulated resume waits for explicit Play cycle "+i);
            vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);var changed=created[^1];
            await vm.HandleEnvironmentAsync(EnvironmentInterruption.AudioChanged,false);
            int count=created.Count;vm.TuneCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(changed.Disposals==1&&created.Count==count&&!vm.PlayCommand.CanExecute(null),"simulated missing endpoint blocks new playback cycle "+i);
            await vm.HandleEnvironmentAsync(EnvironmentInterruption.AudioChanged,true);
            Assert(vm.Current?.PlayRequested==false&&vm.PlayCommand.CanExecute(null),"simulated endpoint return does not restart sound cycle "+i);
        }
        var window=new MainWindow {DataContext=vm,ShowActivated=false};window.Show();await Task.Delay(100);
        int activations=0;window.Activated+=(_,_)=>activations++;
        var hwnd=new WindowInteropHelper(window).Handle;
        var before=DesktopEnvironment.WindowRect(hwnd)!.Value;
        DesktopEnvironment.MoveWithoutActivation(hwnd,new(-20000,-20000,-20000+before.Width,-20000+before.Height));
        var watch=Stopwatch.StartNew();window.EnsureVisible();await Task.Delay(80);
        var after=DesktopEnvironment.WindowRect(hwnd)!.Value;
        Assert(DesktopEnvironment.WorkAreas().Any(a=>after.Left>=a.Left&&after.Top>=a.Top&&after.Right<=a.Right&&after.Bottom<=a.Bottom),"owned offscreen window returns fully into a real work area");
        Assert(watch.ElapsedMilliseconds<2000&&activations==0,"window recovery completes within two seconds without activation");
        watch.Stop();
        vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);
        SendMessage(hwnd,0x0218,new IntPtr(4),IntPtr.Zero);await Until(()=>!vm.Busy);
        SendMessage(hwnd,0x0218,new IntPtr(18),IntPtr.Zero);await Until(()=>!vm.Busy);
        Assert(vm.Current?.PlayRequested==false&&vm.Error.Contains("проснулся"),"real window power-message hook handles only notifications sent to its own test window");
        window.MinWidth=320;window.MinHeight=240;window.Width=560;window.Height=440;window.UpdateLayout();
        var viewport=(Viewbox)window.FindName("PlayerViewport");
        Assert(viewport.StretchDirection==System.Windows.Controls.StretchDirection.DownOnly,"small logical viewport keeps main controls reachable by scaling");
        var catalogue=window.OpenPanel(PlayerPanel.Catalog);catalogue.UpdateLayout();
        var list=(ListBox)catalogue.FindName("StationsList");
        int realized=Enumerable.Range(0,list.Items.Count).Count(i=>list.ItemContainerGenerator.ContainerFromIndex(i) is not null);
        Assert(realized>0&&realized<100,"overflow container preserves finite list virtualization");SaveWindow(window,"small-viewport.png");
        await vm.CloseAsync();window.Close();await Task.Delay(100);
        Assert(created.All(p=>p.Disposals==1),"every simulated interrupted player is disposed once");
        await StabilityOutputBackpressure(origin);
        await StabilitySchedulingPause(origin);
        await StabilityNativeRecovery(origin);
        var endpoint=await Task.Run(DesktopEnvironment.DefaultAudio);
        SaveNew("quick-results.json",new {passed=true,checks,simulatedPowerCycles=20,simulatedDeviceCycles=20,realPowerCycles=0,
            physicalDeviceDisconnects=0,audioDeviceUsed=false,actualMonitorCount=DesktopEnvironment.WorkAreas().Length,
            endpointReadKnown=endpoint.Known,endpointPresent=endpoint.Identity is not null,recoveryMilliseconds=watch.ElapsedMilliseconds});
    }
    private sealed class StalledBufferedSink(int stallMilliseconds):IBufferedPcmOutput
    {
        private readonly Stopwatch elapsed=new();
        private int submitted;
        public bool Permanent;
        public int Writes,MaximumPending,Disposals;
        private int Pending=>Math.Max(0,submitted-(Permanent?0:(int)Math.Max(0,elapsed.ElapsedMilliseconds-stallMilliseconds)/10));
        public bool CanWrite=>Pending<20;
        public void Write(ReadOnlySpan<float> samples) {
            if(!elapsed.IsRunning)elapsed.Start();
            if(!CanWrite)throw new InvalidOperationException("Controlled full output queue");
            submitted++;Writes++;MaximumPending=Math.Max(MaximumPending,Pending);
        }
        public void Reset() {submitted=0;elapsed.Reset();}
        public void Dispose()=>Disposals++;
    }
    private static async Task StabilityOutputBackpressure(Uri origin)
    {
        var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
        var transient=new StalledBufferedSink(700);
        await using(var player=new MixedAudioPlayer(native,manifest,_=>new(new Uri(origin,"/tone/low"),AudioFormat.Mp3),origin,transient)) {
            await player.ApplyAsync(new(1,0,1,AudioActionKind.Play,"tone",null,null,null,.05));
            await Task.Delay(1500);
            SaveNew("transient-output-stall.json",new {stallMilliseconds=700,transient.Writes,transient.MaximumPending,failure=player.LastFailure});
            Assert(player.LastFailure is null&&transient.Writes>40&&transient.MaximumPending==20,"temporary device stall recovers without exceeding the 20-buffer output limit");
        }
        var permanent=new StalledBufferedSink(0) {Permanent=true};
        await using(var player=new MixedAudioPlayer(native,manifest,_=>new(new Uri(origin,"/tone/low"),AudioFormat.Mp3),origin,permanent)) {
            var watch=Stopwatch.StartNew();
            await player.ApplyAsync(new(1,0,1,AudioActionKind.Play,"tone",null,null,null,.05));
            await Until(()=>player.LastFailure is not null,2500);
            Assert(player.LastFailure is {Stage:"output-write",Code:"OUTPUT_STALLED"}&&!player.MixedCapture.Mixer.Running,"permanent device stall times out explicitly and stops the mixer");
            SaveNew("permanent-output-stall.json",new {milliseconds=watch.Elapsed.TotalMilliseconds,permanent.Writes,permanent.MaximumPending,failure=player.LastFailure});
        }
        var stopping=new StalledBufferedSink(0) {Permanent=true};
        await using(var player=new MixedAudioPlayer(native,manifest,_=>new(new Uri(origin,"/tone/low"),AudioFormat.Mp3),origin,stopping)) {
            await player.ApplyAsync(new(1,0,1,AudioActionKind.Play,"tone",null,null,null,.05));
            await Until(()=>stopping.MaximumPending==20);await Task.Delay(40);
            var watch=Stopwatch.StartNew();await player.ApplyAsync(new(2,0,1,AudioActionKind.Stop,null,null,null,null));watch.Stop();
            int writes=stopping.Writes;await Task.Delay(100);
            Assert(watch.ElapsedMilliseconds<250&&stopping.Writes==writes&&player.LastFailure is null,"Stop interrupts full-output waiting without a late write or error");
            SaveNew("stop-during-output-wait.json",new {milliseconds=watch.Elapsed.TotalMilliseconds,stopping.Writes,stopping.MaximumPending});
        }
        var closing=new StalledBufferedSink(0) {Permanent=true};
        var closingPlayer=new MixedAudioPlayer(native,manifest,_=>new(new Uri(origin,"/tone/low"),AudioFormat.Mp3),origin,closing);
        try {
            await closingPlayer.ApplyAsync(new(1,0,1,AudioActionKind.Play,"tone",null,null,null,.05));
            await Until(()=>closing.MaximumPending==20);await Task.Delay(40);
            var watch=Stopwatch.StartNew();await closingPlayer.DisposeAsync();watch.Stop();
            Assert(watch.ElapsedMilliseconds<250&&closingPlayer.LastFailure is null,"closing cancels full-output waiting without timeout or deadlock");
            SaveNew("close-during-output-wait.json",new {milliseconds=watch.Elapsed.TotalMilliseconds,closing.Writes,closing.MaximumPending});
        } finally {await closingPlayer.DisposeAsync();}
        Assert(transient.Disposals==1&&permanent.Disposals==1&&stopping.Disposals==1&&closing.Disposals==1,"all stalled test outputs are disposed once");
    }
    private sealed class PausedPacedSink:IPcmOutput
    {
        private readonly PacedDiagnosticSink inner=new();
        private bool paused;
        public int Writes=>inner.Writes;
        public int MaximumPending=>inner.MaximumPending;
        public void Write(ReadOnlySpan<float> samples) {
            if(!paused) {paused=true;Thread.Sleep(500);}
            inner.Write(samples);
        }
        public void Reset()=>inner.Reset();
        public void Dispose()=>inner.Dispose();
    }
    private static async Task StabilitySchedulingPause(Uri origin)
    {
        var sink=new PausedPacedSink();
        var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
        await using var player=new MixedAudioPlayer(native,manifest,_=>new(new Uri(origin,"/tone/low"),AudioFormat.Mp3),origin,sink);
        await player.ApplyAsync(new(1,0,1,AudioActionKind.Play,"tone",null,null,null,.05));
        await Task.Delay(1300);
        SaveNew("scheduling-pause.json",new {pauseMilliseconds=500,sink.Writes,sink.MaximumPending,failure=player.LastFailure,audioDeviceUsed=false});
        Assert(player.LastFailure is null&&sink.Writes>20&&sink.MaximumPending<20,"runtime scheduling pause does not burst into the bounded output queue");
        await player.ApplyAsync(new(2,0,1,AudioActionKind.Stop,null,null,null,null));
        int written=sink.Writes;await Task.Delay(60);
        Assert(sink.Writes==written&&!player.MixedCapture.Mixer.Running,"Stop after runtime scheduling pause prevents further output");
    }
    private sealed class InterruptibleSink:IPcmOutput
    {
        public volatile bool Fail;public int Disposals;public long Frames;
        public void Write(ReadOnlySpan<float> samples) {if(Fail)throw new InvalidOperationException("Controlled endpoint loss");Interlocked.Add(ref Frames,samples.Length/2);}
        public void Reset() { }
        public void Dispose()=>Interlocked.Increment(ref Disposals);
    }
    private static async Task StabilityNativeRecovery(Uri origin)
    {
        var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
        var players=new List<MixedAudioPlayer>();var sinks=new List<InterruptibleSink>();
        var vm=LabModel(root,p=>LabSession(p,_=> {
            var sink=new InterruptibleSink();sinks.Add(sink);
            var player=new MixedAudioPlayer(native,manifest,_=>new(new Uri(origin,"/tone/low"),AudioFormat.Mp3),origin,sink);players.Add(player);return player;
        }));
        async Task PlayReady() {
            vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);
            await Until(()=>players[^1].Capture is {Frames:>1000},8000);
        }
        try {
            await vm.InitializeAsync();vm.Selected=vm.Visible[0];await PlayReady();
            sinks[0].Fail=true;await Until(()=>players[0].LastFailure is not null&&!players[0].MixedCapture.Mixer.Running);
            await vm.TickAsync();await PlayReady();
            Assert(players.Count==2&&sinks[0].Disposals==1&&players[0].Status.ActiveGeneration is null,"explicit Play recreates a real failed mixer and releases its old output");
            await vm.HandleEnvironmentAsync(EnvironmentInterruption.Suspend);
            await vm.HandleEnvironmentAsync(EnvironmentInterruption.Resume);await vm.TickAsync();
            Assert(players[1].Status.ActiveGeneration is null&&sinks[1].Disposals==1&&vm.Current?.PlayRequested==false,"simulated sleep releases a real decoder without restarting it on resume");
            await PlayReady();Assert(players.Count==3,"explicit Play after simulated resume creates a fresh real decoder");
            await vm.HandleEnvironmentAsync(EnvironmentInterruption.AudioChanged,false);
            await vm.HandleEnvironmentAsync(EnvironmentInterruption.AudioChanged,true);
            Assert(players[2].Status.ActiveGeneration is null&&sinks[2].Disposals==1&&!vm.Current!.PlayRequested,"real decoder is released on simulated endpoint change and remains stopped on return");
        } finally {await vm.CloseAsync();}
        Assert(sinks.All(s=>s.Disposals==1),"all real recovery outputs are disposed exactly once");
    }
    private static async Task StabilitySoak(Uri origin)
    {
        const int seconds=600;
        var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
        var sink=new SilentSink();MixedAudioPlayer? player=null;
        var vm=LabModel(root,p=>LabSession(p,_=>player=new MixedAudioPlayer(native,manifest,_=>new(new Uri(origin,"/tone/low"),AudioFormat.Mp3),origin,sink)));
        var window=new MainWindow {DataContext=vm,ShowActivated=false,Title="TruckRadio · Автоматический бесшумный тест"};
        await vm.InitializeAsync();window.Show();vm.Selected=vm.Visible[0];vm.TuneCommand.Execute(null);await Until(()=>!vm.Busy);
        using var process=Process.GetCurrentProcess();var samples=new List<(double Time,long Memory,int Handles,int Threads,double Cpu)>();
        using var journal=new StreamWriter(new FileStream(Path.Combine(lab,"resources.jsonl"),FileMode.CreateNew,FileAccess.Write,FileShare.Read)) {AutoFlush=true};
        var watch=Stopwatch.StartNew();double next=0;long priorFrames=0;var cpuStart=process.TotalProcessorTime;long baselineThreads=0;
        try {
            while(watch.Elapsed.TotalSeconds<seconds) {
                await vm.TickAsync();
                if(vm.Error.Length>0||player!.LastFailure is not null)throw new InvalidOperationException("Silent endurance playback failed");
                if(watch.Elapsed.TotalSeconds>=next) {
                    process.Refresh();double time=watch.Elapsed.TotalSeconds;long memory=process.PrivateMemorySize64;
                    int handles=process.HandleCount,threads=process.Threads.Count;
                    double cpu=(process.TotalProcessorTime-cpuStart).TotalSeconds/Math.Max(1,time)/Environment.ProcessorCount*100;
                    var mixed=player!.MixedCapture;var decoded=player.Capture;
                    if(time>10)Assert(decoded is {Frames:>1000}&&decoded.Frames>priorFrames,"decoder keeps progressing at "+(int)time+" s");
                    priorFrames=decoded?.Frames??0;samples.Add((time,memory,handles,threads,cpu));
                    journal.WriteLine(JsonSerializer.Serialize(new {seconds=time,privateBytes=memory,workingSet=process.WorkingSet64,handles,threads,cpuPercent=cpu,
                        decodedFrames=decoded?.Frames,mixedFrames=mixed.Frames,started=player.Status.StartedSessions,retired=player.Status.RetiredSessions}));
                    next+=10;if(time>60&&baselineThreads==0)baselineThreads=threads;
                }
                await Task.Delay(100);
            }
            var steady=samples.Where(s=>s.Time>=60).ToArray();
            double first=steady.Take(6).Average(s=>(double)s.Memory),last=steady.TakeLast(6).Average(s=>(double)s.Memory);
            double h0=steady.Take(6).Average(s=>(double)s.Handles),h1=steady.TakeLast(6).Average(s=>(double)s.Handles);
            Assert(last-first<=50*1024*1024,"ten-minute stabilized private-memory growth is within 50 MiB");
            Assert(h1<=h0*1.1+4,"ten-minute handle count stays within the measured baseline tolerance");
            vm.StopCommand.Execute(null);await Until(()=>!vm.Busy);long written=sink.Frames;await Task.Delay(300);
            Assert(player!.Status.ActiveGeneration is null&&!player.MixedCapture.Mixer.Running&&sink.Frames==written,"endurance Stop releases decoder and prevents later PCM");
            await vm.CloseAsync();window.Close();await Task.Delay(100);
            Assert(sink.Disposals==1,"endurance close releases the owned output");
            SaveNew("soak-results.json",new {passed=true,checks,seconds=watch.Elapsed.TotalSeconds,audioDeviceUsed=false,publicStreams=false,
                samples=samples.Count,privateGrowthBytes=last-first,handleBaseline=h0,handleFinal=h1,
                cpuPercent=samples[^1].Cpu,privateBytes=samples[^1].Memory,threadBaseline=baselineThreads,threadFinal=samples[^1].Threads,
                physicalPowerCycles=0,physicalDeviceDisconnects=0});
        } finally {await vm.CloseAsync();window.Close();}
    }
    private static async Task StabilityLive()
    {
        var store=new DesktopSettingsStore(Path.Combine(lab,"settings"));store.Save(DesktopSettings.Defaults());
        var vm=LabModel(root,settingsStore:store);
        var window=new MainWindow {DataContext=vm,Title="TruckRadio · Живые проверки устойчивости",ShowActivated=false};
        using var journal=new StreamWriter(new FileStream(Path.Combine(lab,"live-events.jsonl"),FileMode.CreateNew,FileAccess.Write,FileShare.Read)) {AutoFlush=true};
        int records=0;string lastState="",lastGeometry="";long displayNotification=0;
        void Record(object data) {if(records++<2048) {journal.WriteLine(JsonSerializer.Serialize(new {at=DateTimeOffset.UtcNow,data}));}}
        vm.EnvironmentHandled+=(kind,available,success)=>Record(new {kind=kind.ToString(),endpointAvailable=available,success,playRequested=vm.Current?.PlayRequested,playback=vm.Current?.Playback.ToString()});
        vm.CommandInvoked+=(command,enabled)=>Record(new {kind="command-invoked",command,enabled,playback=vm.Current?.Playback.ToString(),generation=vm.Current?.Generation});
        vm.FailureObserved+=failure=>Record(new {kind="audio-failure",failure});
        var probeTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(250)};
        var hwnd=IntPtr.Zero;
        HwndSourceHook hook=(IntPtr handle,int message,IntPtr wp,IntPtr lp,ref bool handled)=> {
            if(message is 0x007e or 0x02e0 or 0x001a) {
                displayNotification=Stopwatch.GetTimestamp();Record(new {kind="display-notification",message});
            }
            if(message==0x0218)Record(new {kind="power-notification",powerEvent=wp.ToInt32()});
            return IntPtr.Zero;
        };
        probeTimer.Tick+=(_,_)=> {
            if(hwnd==IntPtr.Zero)return;
            string state=$"{vm.Current?.Mode}|{vm.Current?.Playback}|{vm.Current?.PlayRequested}";
            if(state!=lastState) {lastState=state;Record(new {kind="playback-state",state});}
            var rectangle=DesktopEnvironment.WindowRect(hwnd);var work=DesktopEnvironment.WorkAreas();uint dpi=DesktopEnvironment.Dpi(hwnd);
            string geometry=$"{rectangle}|{dpi}|{work.Length}";
            if(geometry!=lastGeometry) {lastGeometry=geometry;Record(new {kind="window-geometry",rectangle,dpi,monitorCount=work.Length});}
            if(displayNotification!=0&&rectangle is {} bounds&&DesktopEnvironment.Fit(bounds,work)==bounds) {
                double ms=Stopwatch.GetElapsedTime(displayNotification).TotalMilliseconds;displayNotification=0;
                Record(new {kind="window-visible-after-display-notification",milliseconds=ms,dpi,monitorCount=work.Length});
            }
        };
        var closed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);window.Closed+=(_,_)=>closed.TrySetResult();
        window.Show();hwnd=new WindowInteropHelper(window).Handle;var hwndSource=HwndSource.FromHwnd(hwnd);hwndSource?.AddHook(hook);probeTimer.Start();
        await vm.InitializeAsync();vm.Search="SR P1";await vm.FilterAsync();vm.Selected=vm.Visible.FirstOrDefault(s=>s.Entry.Id=="station:9a526ed4-6c34-5685-aebb-400db16cf682");
        SaveNew("live-ready.json",new {pid=Environment.ProcessId,ready=vm.Ready,stationSelected=vm.Selected is not null,playRequested=vm.Current?.PlayRequested,
            monitorCount=DesktopEnvironment.WorkAreas().Length,systemSettingsChangedByRunner=false});
        await closed.Task;
        probeTimer.Stop();if(hwndSource is {IsDisposed:false})hwndSource.RemoveHook(hook);
        SaveNew("live-closed.json",new {windowClosed=true,records,playback=vm.Current?.Playback.ToString(),playRequested=vm.Current?.PlayRequested});
    }
    [DllImport("user32.dll")]private static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
}

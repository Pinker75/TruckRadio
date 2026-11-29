using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Data;
using TruckRadio.Desktop;

internal static partial class Program
{
    private static void Stage7LogChecks()
    {
        var folder=Path.Combine(lab,"retention");Directory.CreateDirectory(folder);
        var unrelated=Path.Combine(folder,"keep.txt");File.WriteAllText(unrelated,"preserve");
        for(int i=0;i<30;i++)File.WriteAllBytes(Path.Combine(folder,$"audio-old-{i:00}.jsonl"),new byte[1024*1024]);
        var current=Path.Combine(folder,"audio-current.jsonl");
        Assert(BoundedLog.Append(folder,current,"{\"safe\":true}"),"oversized historical log store is pruned before appending");
        Assert(Directory.GetFiles(folder,"audio-*.jsonl").Sum(p=>new FileInfo(p).Length)<=BoundedLog.StoreLimit,"all retained audio logs together stay <=10 MiB");
        Assert(File.ReadAllText(unrelated)=="preserve","retention leaves unrelated files intact");
        for(int i=0;i<80;i++)BoundedLog.Append(folder,current,new string('x',16000));
        Assert(new FileInfo(current).Length<=BoundedLog.FileLimit,"current log cannot grow past 1 MiB");
        Assert(!BoundedLog.Append(folder,current,new string('x',17000)),"oversized single record is rejected");
        var lockedFolder=Path.Combine(lab,"locked");Directory.CreateDirectory(lockedFolder);
        var locked=Path.Combine(lockedFolder,"audio-held.jsonl");File.WriteAllBytes(locked,new byte[1024]);
        using(var held=new FileStream(locked,FileMode.Open,FileAccess.Read,FileShare.Read))
            Assert(!BoundedLog.Append(lockedFolder,Path.Combine(lockedFolder,"audio-new.jsonl"),"data",storeLimit:1024),"locked logs cause a safe skipped write instead of exceeding the budget");
        Assert(!BoundedLog.Append(folder,Path.Combine(lab,"outside.jsonl"),"data"),"log path outside its retention store is rejected");
        var parallelFolder=Path.Combine(lab,"parallel");
        Parallel.For(0,40,i=>BoundedLog.Append(parallelFolder,Path.Combine(parallelFolder,$"audio-{i}.jsonl"),new string('p',1000),storeLimit:4096));
        Assert(Directory.GetFiles(parallelFolder).Sum(p=>new FileInfo(p).Length)<=4096,"concurrent writers share the total byte budget");
        var journal=new AudioFailureJournal(Path.Combine(lab,"safe-errors"));
        const string marker="DO_NOT_PERSIST_STAGE7";
        var error=new InvalidOperationException("https://user:password@example.invalid/?token="+marker);
        for(int i=0;i<70;i++)journal.Record(AudioFailure.Capture(0,"transport",error));
        Assert(File.ReadAllLines(journal.FilePath!).Length==64&&!File.ReadAllText(journal.FilePath!).Contains(marker),"ordinary error journal preserves its 64-record cap and omits exception text");
        var run=Path.Combine(root,"lab/stage4c-crash/runs","stage7-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(run);
        var prior=Environment.GetEnvironmentVariable("TRUCKRADIO_DIAGNOSTIC_DIR");
        try {
            Environment.SetEnvironmentVariable("TRUCKRADIO_DIAGNOSTIC_DIR",run);
            RunDiagnostics.Install(Dispatcher.CurrentDispatcher);
            RunDiagnostics.Record("test-failure",error,marker);
            var text=File.ReadAllText(Path.Combine(run,"events.jsonl"));
            Assert(!text.Contains(marker)&&!text.Contains("https://")&&text.Contains("InvalidOperationException"),"startup diagnostics retain useful types without messages, URL credentials or arbitrary details");
        } finally {Environment.SetEnvironmentVariable("TRUCKRADIO_DIAGNOSTIC_DIR",prior);}
        var diagnostic=Path.Combine(lab,"diagnostic-retention");
        for(int i=0;i<5;i++){var dir=Path.Combine(diagnostic,i.ToString());Directory.CreateDirectory(dir);File.WriteAllBytes(Path.Combine(dir,"events.jsonl"),new byte[1024]);}
        Assert(BoundedLog.Append(diagnostic,Path.Combine(diagnostic,"new/events.jsonl"),"safe",diagnostic:true,storeLimit:2048),"startup retention spans multiple run directories");
        Assert(Directory.GetFiles(diagnostic,"events.jsonl",SearchOption.AllDirectories).Sum(p=>new FileInfo(p).Length)<=2048,"startup logs have an aggregate byte limit");
    }

    private static async Task Stage7Load(Uri origin)
    {
        var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
        using var process=Process.GetCurrentProcess();var resource=new List<object>();
        long order=0,generation=0;
        await using(var player=new AudioService(native,manifest,id=>new(new Uri(origin,id=="drop"?"/stage7/drop":id=="a"?"/tone/low":"/tone/high"),AudioFormat.Mp3),origin)) {
            async Task Play(string id) {
                long selected=++generation;
                await player.ApplyAsync(new(++order,0,selected,AudioActionKind.Play,id,null,null,null));
                await Until(()=>player.Capture is {Frames:>=960} pcm&&pcm.Generation==selected,8000);
                Assert(player.LastFailure is null,"decoded selected native generation "+selected);
            }
            void Sample(int count) {process.Refresh();resource.Add(new{switches=count,privateBytes=process.PrivateMemorySize64,workingSet=process.WorkingSet64,handles=process.HandleCount,threads=process.Threads.Count,managedBytes=GC.GetTotalMemory(false),gc0=GC.CollectionCount(0),gc1=GC.CollectionCount(1),gc2=GC.CollectionCount(2)});}
            for(int i=0;i<500;i++) {
                await Play(i%2==0?"a":"b");
                if((i+1)%25==0){Sample(i+1);SaveProgress();}
            }
            void SaveProgress()=>File.WriteAllText(Path.Combine(lab,"load-progress.json"),JsonSerializer.Serialize(new{generation,resource}));
            for(int i=0;i<50;i++) {
                long selected=++generation;
                await player.ApplyAsync(new(++order,0,selected,AudioActionKind.Play,"drop",null,null,null));
                await Until(()=>player.LastFailure is {} failure&&failure.Generation==selected,8000);
                Assert(player.LastFailure is {Stage:"transport"},"real HTTP body interruption reported "+i);
                await Play("a");
            }
            await player.ApplyAsync(new(++order,0,++generation,AudioActionKind.Stop,null,null,null,null));
            await player.FlushAsync();long started=player.Status.StartedSessions;
            await Task.Delay(300);
            Assert(player.Status.ActiveGeneration is null&&player.Status.StartedSessions==started,"Stop after stress retires decoder and starts no later attempts");
            Assert(player.Status.StartedSessions==player.Status.RetiredSessions,"all native sessions retired after switches and HTTP failures");
            Sample(500);SaveNew("native-status.json",player.Status);
        }
        var catalog=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));var fake=new FakePlayer();
        await using(var session=LabSession(catalog,_=>fake)) {
            var stations=catalog.Stations.Where(s=>s.Playable&&s.RegionId=="ets2:region:france").Take(2).ToArray();
            long old=0;
            for(int i=0;i<500;i++) {
                var selected=await session.DispatchAsync(new SelectManual(stations[i%2].Id));
                fake.Feedback.Enqueue(new(old,AudioFeedbackKind.Playing));
                var after=await session.DispatchAsync(new Tick());
                Assert(after.StationId==stations[i%2].Id&&after.Generation==selected.Generation,"late callback cannot restore retired station "+i);old=selected.Generation;
            }
            await session.DispatchAsync(new Stop());int actions=fake.Actions.Count;
            fake.Feedback.Enqueue(new(old,AudioFeedbackKind.Playing));var stopped=await session.DispatchAsync(new Tick());
            Assert(!stopped.PlayRequested&&fake.Actions.Count==actions,"late callback cannot undo Stop after 500 coordinator selections");
        }
        process.Refresh();bool memoryBudget=process.PrivateMemorySize64<=350L*1024*1024;
        SaveNew("results.json",new{passed=memoryBudget,functionalPassed=true,memoryBudgetPassed=memoryBudget,checks,switches=500,httpBodyInterruptions=50,recoveries=50,resource,physicalAudio=false,liveGame=false});
        Assert(memoryBudget,"private bytes after stress stay within 350 MiB");
    }

    private static async Task Stage7Memory(Uri origin)
    {
        var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
        var refs=new List<WeakReference>();var samples=new List<object>();using var process=Process.GetCurrentProcess();
        void Sample(string label){process.Refresh();samples.Add(new{label,privateBytes=process.PrivateMemorySize64,managedBytes=GC.GetTotalMemory(false),heapBytes=GC.GetGCMemoryInfo().HeapSizeBytes,collections=GC.CollectionCount(2),alive=refs.Count(r=>r.IsAlive)});}
        await using(var player=new AudioService(native,manifest,_=>new(new Uri(origin,"/tone/low"),AudioFormat.Mp3),origin)) {
            for(int i=1;i<=100;i++) {
                await player.ApplyAsync(new(i,0,i,AudioActionKind.Play,"tone",null,null,null));
                await Until(()=>player.Capture is {Frames:>=960} pcm&&pcm.Generation==i,8000);
                refs.Add(InputReference(player));
                if(i%25==0)Sample("switch-"+i);
            }
            await player.ApplyAsync(new(101,0,101,AudioActionKind.Stop,null,null,null,null));await player.FlushAsync();
            Sample("stopped-before-gc");
            GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();Sample("stopped-after-test-only-full-gc");
        }
        await Task.Delay(1000);GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();Sample("disposed-after-test-only-full-gc");
        SaveNew("results.json",new{passed=refs.Count(r=>r.IsAlive)<=1,refs=refs.Count,samples,fullGcOnlyInDiagnosticTest=true});
        Assert(refs.Count(r=>r.IsAlive)<=1,"retired decoder inputs become collectible after native event detachment");
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference InputReference(AudioService player)
    {
        var session=typeof(AudioService).GetField("current",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(player)!;
        return new(session.GetType().GetField("input",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(session));
    }

    private static async Task Stage7Latency(Uri origin)
    {
        var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
        var results=new List<object>();long order=0,generation=0;
        foreach(var (route,format,budget) in new[]{("/stream/mp3",AudioFormat.Mp3,5000.0),("/stream/aac-lc",AudioFormat.Aac,5000.0),("/stream/hls-ts",AudioFormat.HlsTransportStream,12000.0)}) {
            var sink=new SilentSink();var times=new List<double>();
            await using(var player=new MixedAudioPlayer(native,manifest,_=>new(new Uri(origin,route),format),origin,sink)) {
                for(int i=0;i<20;i++) {
                    long selected=++generation;var timer=Stopwatch.StartNew();
                    await player.ApplyAsync(new(++order,0,selected,AudioActionKind.Play,"tone",null,null,null,.05));
                    await Until(()=>player.Capture is {Frames:>=960} pcm&&pcm.Generation==selected,16000);
                    await Until(()=>player.MixedCapture.Mixer.SourceReady,1000);
                    times.Add(timer.Elapsed.TotalMilliseconds);
                    Assert(player.LastFailure is null,"mixed pipeline produces PCM for "+format+" sample "+i);
                    await player.ApplyAsync(new(++order,0,++generation,AudioActionKind.Stop,null,null,null,null));
                    await player.FlushAsync();
                }
            }
            double p95=times.Order().ElementAt((int)Math.Ceiling(times.Count*.95)-1);
            results.Add(new{route,format=format.ToString(),samples=times,p95Milliseconds=p95,budgetMilliseconds=budget});
            Assert(p95<=budget,"local mixed pipeline p95 within budget: "+format);
        }
        SaveNew("results.json",new{passed=true,checks,results,physicalAudio=false,publicStreams=false});
    }

    private static async Task Stage7Public()
    {
        var catalog=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));var hints=VerifiedStreamFormats.Load(root,catalog);
        var native=Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2");var manifest=Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json");
        var selected=new List<StationEntry>();
        foreach(var (format,count) in new[]{(AudioFormat.Mp3,7),(AudioFormat.Aac,7),(AudioFormat.HlsTransportStream,6)})
            selected.AddRange(catalog.Stations.Where(s=>s.Playable&&hints.TryGetValue(s.Id,out var known)&&known==format).GroupBy(s=>s.Address).Select(g=>g.First()).Take(count));
        Assert(selected.Count==20,"public observation sample has 20 distinct catalog streams across MP3/AAC/HLS");
        var observations=new List<object>();
        foreach(var row in selected) {
            await using var player=new AudioService(native,manifest,_=>new(new Uri(row.Address!),AudioFormat.Auto,hints[row.Id]));
            var watch=Stopwatch.StartNew();await player.ApplyAsync(new(1,0,1,AudioActionKind.Play,row.Id,null,null,null));
            while(watch.ElapsedMilliseconds<16000&&player.LastFailure is null&&player.Capture is not {Frames:>=960,NonzeroSamples:>0})await Task.Delay(20);
            bool decoded=player.LastFailure is null&&player.Capture is {Frames:>=960,NonzeroSamples:>0};
            observations.Add(new{row.Id,row.Name,host=new Uri(row.Address!).Host,expectedFormat=hints[row.Id].ToString(),decoded,
                milliseconds=watch.Elapsed.TotalMilliseconds,failure=player.LastFailure,observationTimedOut=!decoded&&player.LastFailure is null});
            await player.ApplyAsync(new(2,0,2,AudioActionKind.Stop,null,null,null,null));await player.FlushAsync();
            File.WriteAllText(Path.Combine(lab,"progress.json"),JsonSerializer.Serialize(observations));
            Console.WriteLine("OBSERVED public stream "+observations.Count+": decoded="+decoded);
        }
        SaveNew("results.json",new{completed=true,total=20,observations,physicalAudio=false,publicStreams=true,externalAvailabilityIsNotAnAppAssertion=true});
    }
}

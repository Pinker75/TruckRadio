using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Text.Json;
using TruckRadio.Application;
using TruckRadio.Telemetry;

var root = Path.GetFullPath(args.Single());
var lab = Path.Combine(root, Environment.GetEnvironmentVariable("TRUCKRADIO_BRIDGE_LAB") ?? "lab/stage3c");
var checks = new List<object>(); object? stress = null;
try
{
    void Check(string name, Action action) { action(); checks.Add(new { name, passed = true }); Console.WriteLine("PASS " + name); }
    Check("native-python-csharp-golden", () => {
        var bytes = File.ReadAllBytes(Path.Combine(lab,"native-golden.bin"));
        Assert(bytes.SequenceEqual(File.ReadAllBytes(Path.Combine(root,"lab/stage3b/fixtures/valid.bin"))),"native/Python bytes differ");
        var ep = new TelemetryEndpoint(4242,Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"),true);
        Assert(TelemetryProtocol.Decode(bytes,ep,out var decoded)==TelemetryReadStatus.Accepted && decoded!.Frame.X==123.25,"C# decode native fixture");
    });
    foreach(var mode in new[]{"ats","api","schema","badparams","fail1","fail2","fail3","fail4","fail5","fail6","fail7","fail8","fail9"})
        Check("reject-and-rollback-"+mode, () => { using var host=new Host(lab,"host",mode); Assert(host.Result!=0 && host.Events==0 && host.Channels==0,"failed init leaked registration"); host.FinishRejected(); });
    foreach(var executable in new[]{"wrong-version-host","unversioned-host"})
        Check("reject-"+executable, () => { using var host=new Host(lab,executable); Assert(host.Result==-1 && host.Events==0,"actual EXE version validation");host.FinishRejected(); });
    foreach(var (executable, version) in new[]{("older-host","1.60.1.9"),("newer-host","1.62.1.9"),("minimum-host","1.14.1.9")})
        Check("compatible-sdk-"+version, () => {
            using var host=new Host(lab,executable);
            Assert(host.Result==0&&host.Channels==3,"compatible SDK channels register across game versions");
            var source=new MappedTelemetrySource(host.Endpoint!);
            var coordinator=Coordinator();
            for(var i=1;i<=3;i++) {
                host.Frame("normal");var poll=source.Poll();
                Assert(poll.ReadResult.Frame?.GameVersion==version,"actual EXE version is retained");
                coordinator.Dispatch(i*250,poll.Event);
            }
            Assert(coordinator.State.Connection==ConnectionState.Driving,"new version reaches application through native bridge and reader");
            host.Close();
        });
    Check("native-lifecycle-and-position", () => {
        using var host=new Host(lab);
        Assert(host.Result==0&&host.Events==6&&host.Channels==3,"SDK registrations");
        var reader=new MappedTelemetryReader(host.Endpoint!);
        var initial=reader.Read();Assert(initial.Status==TelemetryReadStatus.Accepted&&!initial.Frame!.PositionValid,"initial state");
        host.Frame("normal"); var first=reader.Read();
        Assert(first.Frame!.PositionValid&&first.Frame.X==1&&first.Frame.Z==-1&&first.Frame.GameVersion=="1.61.1.9"&&first.LoadCounter==1,"native source identity and position");
        host.Frame("head");var positioned=reader.Read();
        var expected=HeadOracle(2);
        Assert(Math.Abs(positioned.Frame!.X-expected.X)<1e-6&&Math.Abs(positioned.Frame.Z-expected.Z)<1e-6,"original head anchor and float rounding");
        host.Frame("pause");var pause=reader.Read(); Assert(pause.Frame!.Paused&&pause.Frame.Heartbeat>positioned.Frame.Heartbeat,"paused heartbeat");
        host.Frame("pause");Assert(reader.Read().Frame!.Paused,"paused repeated SDK frame without channels");
        host.Frame("resume");Assert(!reader.Read().Frame!.Paused,"resume");
        host.Frame("wrongthread");Assert(reader.Read().Status==TelemetryReadStatus.Duplicate,"wrong thread callback must not publish");
        foreach(var invalid in new[]{"null","missing","nan","type","removed","badconfig"}) {
            host.Frame(invalid); Assert(!reader.Read().Frame!.PositionValid,"bad channel/config:"+invalid);
            host.Frame("config"); Assert(reader.Read().Frame!.PositionValid,"configuration recovery");
        }
        host.Command("doubleinit"); Assert(host.Line()=="-3","second init");
        host.Command("shutdown");Assert(host.Line()=="STOPPED","shutdown ack");
        Assert(reader.Read().Status==TelemetryReadStatus.Missing,"shutdown released publisher handles");
        host.Command("reinit");Assert(host.Line()=="0","reinit ok");var next=host.Line();
        Assert(next!=host.Endpoint!.MappingName&&next.Contains("TruckRadio.Lab"),"new UUID on reinit");
        host.Close();
    });
    Check("native-stopped-frame-and-disposal", () => {
        using var host=new Host(lab);var endpoint=host.Endpoint!;
        using(var held=MemoryMappedFile.OpenExisting(endpoint.MappingName,MemoryMappedFileRights.Read)) {
            host.Command("shutdown");Assert(host.Line()=="STOPPED","shutdown ack");
            Assert(new MappedTelemetryReader(endpoint).Read().Status==TelemetryReadStatus.Stopped,"terminal native frame");
        }
        Assert(new MappedTelemetryReader(endpoint).Read().Status==TelemetryReadStatus.Missing,"last reader handle released");host.Close();
    });
    Check("native-origin-and-crash", () => {
        using var host=new Host(lab);var reader=new MappedTelemetryReader(host.Endpoint!);
        host.Frame("origin");var result=reader.Read();
        Assert(result.Status==TelemetryReadStatus.Accepted&&result.Frame!.PositionValid&&result.Frame.X==0&&result.Frame.Z==0,"native origin is valid");
        host.Process.Kill(entireProcessTree:true);host.Process.WaitForExit();
        Assert(reader.Read().Status==TelemetryReadStatus.Missing,"crashed native writer not rediscovered or created");
    });
    Check("sdk-events-to-application-gate", () => {
        using var host=new Host(lab); var source=new MappedTelemetrySource(host.Endpoint!);
        var coordinator=Coordinator();coordinator.Dispatch(0,new SetAuto());coordinator.Dispatch(0,new Play());
        long time=0;
        CoordinatorSnapshot Poll(string command) { host.Frame(command);time+=250;return coordinator.Dispatch(time,source.Poll().Event); }
        Assert(Poll("normal").Connection==ConnectionState.WaitingForDriving,"first load");
        Poll("normal");Assert(Poll("normal").Connection==ConnectionState.Driving,"three coherent native frames");
        foreach(var change in new[]{"load","ferry","train"}) {
            Assert(Poll(change).Connection==ConnectionState.WaitingForDriving,"event resets source: "+change);
            Poll("normal"); Assert(Poll("normal").Connection==ConnectionState.Driving,"event recovery: "+change);
        }
        Assert(Poll("pause").Connection==ConnectionState.Paused,"pause integration");
        Poll("resume");Poll("normal");Assert(Poll("normal").Connection==ConnectionState.Driving,"resume gate");
        var stale=coordinator.Dispatch(time+3250,new Tick());Assert(stale.Connection==ConnectionState.Stale,"native source stall");
        host.Close();
    });
    Check("native-100000-callback-publications", () => {
        using var host=new Host(lab);var reader=new MappedTelemetryReader(host.Endpoint!);
        host.Frame("normal");Assert(reader.Read().Frame!.X==1,"first publication observed before stress");
        host.Command("stress");Assert(host.Line()=="FIRST","stress ready");
        var done=host.Process.StandardOutput.ReadLineAsync();host.Command("SEEN");
        int accepted=0,busy=0,duplicate=0;long last=0;var watch=Stopwatch.StartNew();
        while(!done.IsCompleted) {
            Assert(watch.Elapsed<TimeSpan.FromSeconds(30),"stress timeout");
            var result=reader.Read();
            if(result.Status==TelemetryReadStatus.Accepted) {
                var f=result.Frame!; var n=(f.Sequence-4)/2;
                Assert(n>=1&&n<=100000&&f.Sequence>last&&f.X==n&&f.Z==-n&&f.Active&&!f.Paused&&f.PositionValid&&
                    result.LoadCounter==1+n/10000&&result.TeleportCounter==n/15000,"mixed native publication");
                last=f.Sequence;accepted++;
            }
            else if(result.Status==TelemetryReadStatus.Busy)busy++;
            else if(result.Status==TelemetryReadStatus.Duplicate)duplicate++;
            else throw new Exception("native stress status: "+result.Status);
        }
        Assert(done.GetAwaiter().GetResult()=="DONE"&&accepted>=10,"insufficient concurrent native reads");
        var final=reader.Read();Assert(final.Frame!.Sequence==200004&&final.Frame.X==100000,"final stress frame");
        stress=new { publications=100000, acceptedConcurrentSnapshots=accepted,busy,duplicate,inconsistentAccepted=0,elapsedMilliseconds=watch.ElapsedMilliseconds };
        host.Close();
    });
    Check("legacy-original-revision12-fixtures", () => {
        foreach(var (name,expected) in new[]{("ets2",LegacyReadStatus.Diagnostic),("ats",LegacyReadStatus.UnsupportedGame),
            ("paused",LegacyReadStatus.Diagnostic),("origin",LegacyReadStatus.Diagnostic),("unknown-revision",LegacyReadStatus.UnsupportedLayout),("nonfinite",LegacyReadStatus.InvalidPayload)}) {
            var bytes=File.ReadAllBytes(Path.Combine(root,"lab/stage1/telemetry-fixtures",name+".bin"));
            var result=LegacyTelemetryReader.Decode(bytes);
            Assert(result.Status==expected,"legacy fixture:"+name);
            if(result.Snapshot is {} s) Assert(!s.AutomaticSelectionAllowed&&!s.GameVersionVerified&&!s.AtomicSnapshotVerified,"legacy must remain diagnostic");
            Assert(result.ToApplicationEvent() is SourceUnavailable,"no legacy coordinates in Frames");
        }
    });
    Check("legacy-read-only-mapping-and-manual", () => {
        var name=@"Local\TruckRadio.LegacyLab."+Guid.NewGuid().ToString("N");
        var bytes=File.ReadAllBytes(Path.Combine(root,"lab/stage1/telemetry-fixtures/ets2.bin"));
        var reader=new LegacyTelemetryReader(name);Assert(reader.Read().Status==LegacyReadStatus.Missing,"no implicit legacy mapping creation");
        using(var mapping=MemoryMappedFile.CreateNew(name,bytes.Length)) {
            using var view=mapping.CreateViewAccessor();view.WriteArray(0,bytes,0,bytes.Length);
            var c=Coordinator();c.Dispatch(0,new SelectManual("s"));c.Dispatch(0,new Play());c.DrainActions();
            for(int i=1;i<=100;i++) {var result=reader.Read();Assert(result.Status==LegacyReadStatus.Diagnostic,"explicit known layout");
                var state=c.Dispatch(i,result.ToApplicationEvent());Assert(state.Mode==SelectionMode.Manual&&state.StationId=="s","manual retained");}
            var after=new byte[bytes.Length];view.ReadArray(0,after,0,after.Length);Assert(bytes.SequenceEqual(after),"legacy reader altered mapping");
            c.Dispatch(101,new SetAuto());var snapshot=c.Dispatch(102,reader.Read().ToApplicationEvent());
            Assert(snapshot.Connection==ConnectionState.Incompatible&&!c.DrainActions().Any(a=>a.Kind==AudioActionKind.Play),"legacy cannot start Auto");
        }
        Assert(reader.Read().Status==LegacyReadStatus.Missing,"legacy handles released");
        foreach(var (size,status) in new[]{(4096,LegacyReadStatus.ShortFrame),(65536,LegacyReadStatus.UnsupportedLayout)}) {
            using var other=MemoryMappedFile.CreateNew(name,size);
            Assert(reader.Read().Status==status,"unexpected legacy mapping capacity");
        }
        Assert(LegacyTelemetryReader.Decode(bytes.AsSpan(0,21600)).Status==LegacyReadStatus.ShortFrame,"legacy short buffer");
        bytes[0]=2;Assert(LegacyTelemetryReader.Decode(bytes).Status==LegacyReadStatus.InvalidPayload,"legacy invalid bool");
    });
    File.WriteAllText(Path.Combine(lab,"bridge-results.json"),JsonSerializer.Serialize(new{passed=true,scenarios=checks.Count,checks,stress},new JsonSerializerOptions{WriteIndented=true})+"\n");
}
catch(Exception error) { Console.Error.WriteLine(error);Environment.ExitCode=1; }

static void Assert(bool condition,string reason) { if(!condition)throw new Exception(reason); }
static RadioCoordinator Coordinator()=>new(new RadioMap("ets2:profile:dlc",[new("c","town","r",0,0)],
    [new("r")], [new("s","r")]));

// Independent port of the original C# head calculation (the native host supplies zero config).
static (double X,double Z) HeadOracle(double origin) {
    static (float X,float Y,float Z) Rotate(double h,double p,double r,(float X,float Y,float Z) v) {
        h*=2*Math.PI;p*=2*Math.PI;r*=2*Math.PI;
        var x=v.X*Math.Cos(r)-v.Y*Math.Sin(r);var y=v.X*Math.Sin(r)+v.Y*Math.Cos(r);
        var py=y*Math.Cos(p)-v.Z*Math.Sin(p);var pz=y*Math.Sin(p)+v.Z*Math.Cos(p);
        return ((float)(x*Math.Cos(h)+pz*Math.Sin(h)),(float)py,(float)(-x*Math.Sin(h)+pz*Math.Cos(h)));
    }
    var a=Rotate(.125,.0625,.03125,(4,5,6));
    var b=Rotate(.25,.125,.0625,((float)(1+a.X),(float)(2+a.Y),(float)(3+a.Z)));
    return(origin+b.X,-origin+b.Z);
}

sealed class Host:IDisposable {
    public Process Process {get;}
    public int Result {get;} public int Events {get;} public int Channels {get;}
    public TelemetryEndpoint? Endpoint {get;}
    public Host(string lab,string executable="host",string mode="normal") {
        var start=new ProcessStartInfo(Path.Combine(lab,"native",executable+".exe")){UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};
        start.ArgumentList.Add(Path.Combine(lab,"native/lab/TruckRadio.TelemetryBridge.dll"));start.ArgumentList.Add(mode);
        Process=Process.Start(start)??throw new Exception("native host start failed");
        try {
            var status=Line().Split(' ');Result=int.Parse(status[0]);Events=int.Parse(status[1]);Channels=int.Parse(status[2]);
            if(status[3]!="0")throw new Exception("SDK called from worker thread");
            var name=Line();if(Result==0) {
                var session=Guid.ParseExact(name[(name.LastIndexOf('.')+1)..],"N");Endpoint=new(Process.Id,session,true);
                if(name!=Endpoint.MappingName)throw new Exception("unexpected native endpoint");
            }
        } catch { Dispose();throw; }
    }
    public string Line()=>Process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult()??throw new Exception("native host EOF: "+Process.StandardError.ReadToEnd());
    public void Command(string text){Process.StandardInput.WriteLine(text);Process.StandardInput.Flush();}
    public void Frame(string mode){Command(mode);if(Line()!="FRAME")throw new Exception("frame ack");}
    public void FinishRejected(){Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();if(Process.ExitCode!=0)throw new Exception("init rollback failed");}
    public void Close(){Command("close");if(Line()!="CLOSED 0 0 0")throw new Exception("native cleanup leaked");FinishRejected();}
    public void Dispose(){if(!Process.HasExited){Process.Kill(entireProcessTree:true);Process.WaitForExit();}Process.Dispose();}
}

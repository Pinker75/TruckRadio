using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TruckRadio.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        string root=Path.GetFullPath(args[0]),run=Path.GetFullPath(args[1]);
        Directory.CreateDirectory(run);Directory.SetCurrentDirectory(run);
        string diagnostic=Path.Combine(run,"lab/stage4c-crash/runs/connections");Directory.CreateDirectory(diagnostic);
        Environment.SetEnvironmentVariable("TRUCKRADIO_DIAGNOSTIC_DIR",diagnostic);
        var app=new System.Windows.Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary {Source=new Uri("/TruckRadio.Desktop;component/Theme.xaml",UriKind.Relative)});
        RunDiagnostics.Install(app.Dispatcher);
        var checks=new List<string>();
        void Check(bool condition,string name){if(!condition)throw new InvalidOperationException(name);checks.Add(name);Console.WriteLine("PASS "+name);}
        void CaptureWindow(Window window,string name)
        {
            window.UpdateLayout();
            var bitmap=new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);
            bitmap.Render(window);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
            using var output=File.Create(Path.Combine(run,name));png.Save(output);
        }
        // Use the production theme with the harness startup and normal WPF shutdown.
        return RunChecks();
        int RunChecks()
        {
            // Dispatch through a separate WPF application is unnecessary: use the existing dispatcher.
            int code=0;
            app.Dispatcher.BeginInvoke(async ()=>{
                try {
                    string bridge=Path.Combine(root,"lab/stage3c/native/TruckRadio.TelemetryBridge.dll");
                    string native=Path.Combine(root,Environment.GetEnvironmentVariable("TRUCKRADIO_BRIDGE_LAB")??"lab/stage3c","native");
                    string game=Path.Combine(run,"Игра с пробелами");
                    string exe=Path.Combine(game,"bin/win_x64/eurotrucks2.exe");Directory.CreateDirectory(Path.GetDirectoryName(exe)!);File.Copy(Path.Combine(native,"host.exe"),exe);
                    string log=Path.Combine(run,"Документы/game.log.txt");
                    var installation=new GameInstallation(exe,log);
                    bool running=false;
                    var installer=new TelemetryInstaller(bridge,()=>running);
                    var settings=new GameConnectionSettings(root,installer);
                    Check(!settings.CanInstall,"Installation disabled before saving verified paths");
                    settings.GameFolder=game;settings.LogPath=log;
                    Check(!settings.CanInstall,"Selecting a folder alone does not enable installation");
                    await settings.SaveAsync();
                    Check(settings.CanInstall&&File.Exists(GameConnectionSettings.ConfigPath),"Validated paths persist atomically and enable installation");
                    Check(GameDiscovery.Installation(root).Exe==Path.GetFullPath(exe),"Discovery uses saved settings without editing package JSON");
                    var restart=new GameConnectionSettings(root,installer);
                    Check(restart.GameFolder==game&&restart.LogPath==Path.GetFullPath(log)&&!restart.CanInstall,"Saved paths reload, installation requires fresh validation");
                    settings.GameFolder=game+"-other";
                    Check(!settings.CanInstall,"Changing the selected path disables installation");
                    settings.GameFolder=game;running=true;await settings.InstallAsync();
                    string target=Path.Combine(Path.GetDirectoryName(exe)!,"plugins/TruckRadio.TelemetryBridge.dll");
                    Check(!File.Exists(target)&&settings.Notice.Contains("Закройте"),"Running game blocks installation before creating plugin file");
                    running=false;await settings.InstallAsync();
                    Check(TelemetryInstaller.Hash(target)==TelemetryInstaller.BridgeHash,"Button installs exactly the verified DLL in win_x64/plugins");
                    string other=Path.Combine(Path.GetDirectoryName(target)!,"OtherPlugin.dll");File.WriteAllText(other,"untouched");
                    await settings.InstallAsync();
                    Check(settings.Notice.Contains("уже установлена")&&File.ReadAllText(other)=="untouched","Identical DLL is idempotent and other plugins are untouched");
                    string previousBridge=Path.Combine(root,"dist/TruckRadio-2026-11-28-final/Подключение телеметрии ETS2/TruckRadio.TelemetryBridge.dll");
                    if(File.Exists(previousBridge)) {
                        File.Copy(previousBridge,target,true);await settings.InstallAsync();
                        Check(TelemetryInstaller.Hash(target)==TelemetryInstaller.PreviousBridgeHash&&settings.Notice.Contains("прежняя телеметрия"),"Previous verified bridge is preserved with explicit upgrade instructions");
                    }
                    File.WriteAllText(target,"existing foreign plugin");await settings.InstallAsync();
                    Check(File.ReadAllText(target)=="existing foreign plugin"&&settings.Notice.Contains("не заменён"),"Different existing DLL is never overwritten");
                    string corrupt=Path.Combine(run,"corrupt.dll");File.WriteAllText(corrupt,"bad");
                    bool rejected=false;try {new TelemetryInstaller(corrupt,()=>false).Install(installation);}catch(InvalidDataException){rejected=true;}
                    Check(rejected&&File.ReadAllText(target)=="existing foreign plugin","Damaged source DLL is rejected before any replacement");
                    foreach(var host in new[]{"older-host","newer-host","minimum-host"}) {
                        File.Copy(Path.Combine(native,host+".exe"),exe,true);await settings.SaveAsync();
                        Check(settings.CanInstall&&settings.Notice.Contains("не проверена на практике"),"Compatible untested build can configure telemetry: "+host);
                    }
                    foreach(var host in new[]{"wrong-version-host","unversioned-host"}) {
                        File.Copy(Path.Combine(native,host+".exe"),exe,true);await settings.SaveAsync();
                        Check(!settings.CanInstall,"Unsupported or missing EXE version blocks installation: "+host);
                    }
                    File.WriteAllText(exe,"damaged game executable");await settings.SaveAsync();
                    Check(!settings.CanInstall,"Damaged executable blocks installation");
                    var pe=File.ReadAllBytes(Path.Combine(native,"host.exe"));
                    int header=System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(pe.AsSpan(0x3c));
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(pe.AsSpan(header+4),0x14c);
                    File.WriteAllBytes(exe,pe);await settings.SaveAsync();
                    Check(!settings.CanInstall,"An x86 executable cannot enable the x64 plugin installer");
                    File.Copy(bridge,exe,true);await settings.SaveAsync();
                    Check(!settings.CanInstall,"A DLL renamed to eurotrucks2.exe is rejected");
                    File.Copy(Path.Combine(native,"newer-host.exe"),exe,true);
                    using(var host=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) {
                        UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
                        ArgumentList={Path.Combine(native,"lab/TruckRadio.TelemetryBridge.dll")}
                    })!) {
                        try {
                            Check((await host.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)))!.StartsWith("0 "),"New-version synthetic SDK host starts");
                            await host.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
                            var process=new PilotProcess(host.Id,exe);
                            Check(process.Available(),"Selected running installation is accepted without a pinned executable hash");
                            rejected=false;try {new PilotProcess(host.Id,Path.Combine(native,"host.exe"));}catch(InvalidDataException){rejected=true;}
                            Check(rejected,"A process from a different executable path is rejected");
                            await host.StandardInput.WriteLineAsync("close");await host.StandardInput.FlushAsync();
                            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                            Check(!process.Available(),"Exited process cannot remain connected");
                        } finally {if(!host.HasExited) {host.Kill();await host.WaitForExitAsync();}}
                    }
                    string junctionExe=Path.Combine(run,"junction/game/bin/win_x64/eurotrucks2.exe");File.Copy(Path.Combine(native,"host.exe"),junctionExe);
                    rejected=false;try {installer.Install(new(junctionExe,log));}catch(IOException){rejected=true;}
                    Check(rejected&&!Directory.GetFiles(Path.Combine(run,"junction/target")).Any(),"Redirected plugins folder is rejected without writing through a junction");

                    // Render real settings controls with the fixed dark palette; no game or audio actions.
                    var endpoint=new TruckRadio.Telemetry.TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);
                    using var writer=new LabPublisher(endpoint);
                    var vm=new RadioViewModel(root,liveEndpoint:endpoint);
                    foreach(var theme in new[]{"Dark"}) {
                            var window=new AuxiliaryWindow(PlayerPanel.Settings,vm,null);
                        window.Show();window.UpdateLayout();
                        var button=(Button)window.FindName("InstallTelemetryButton");
                        Check(!button.IsEnabled,"Real install button is disabled initially in "+theme);
                        CaptureWindow(window,"settings-"+theme+".png");
                        window.Close();
                    }
                    await vm.InitializeAsync();
                    Check(vm.Ready,"Current catalog initializes before screenshot capture");
                    var package=TruckRadio.Data.CountryCatalogs.AttachIfPresent(root,TruckRadio.Data.CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2")));
                    var preset=TruckRadio.Data.GeographyPreset.Load(Path.Combine(root,TruckRadio.Data.GeographyPreset.RelativePath),package);
                    var paris=package.CreateMap(preset.ProfileId,preset.ArrayIds).Cities.First(c=>c.GameName=="paris");
                    for(var sample=1;sample<=3;sample++) {writer.Publish(sample,paris.X,paris.Z);await vm.TickAsync();}
                    Check(vm.Visible.Count>0&&vm.Current is {PlayRequested:false},"Synthetic Paris coordinates expose current stations without playback");
                    var catalogWindow=new AuxiliaryWindow(PlayerPanel.Catalog,vm,null) {ShowActivated=false};
                    try {catalogWindow.Show();CaptureWindow(catalogWindow,"catalog-source.png");}
                    finally {catalogWindow.Close();}
                    await vm.CloseAsync();
                    File.WriteAllText(Path.Combine(run,"connection-results.json"),JsonSerializer.Serialize(new {passed=true,checks,realGameModified=false,physicalAudio=false},new JsonSerializerOptions {WriteIndented=true}));
                }catch(Exception e){Console.Error.WriteLine(e);code=1;}
                finally{app.Shutdown(code);}
            });
            return app.Run();
        }
    }
}

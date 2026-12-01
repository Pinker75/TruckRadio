// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string root=Path.GetFullPath(args[0]),run=Path.GetFullPath(args[1]);Directory.CreateDirectory(run);
        Directory.SetCurrentDirectory(run);
        string diagnostic=Path.Combine(run,"lab/stage4c-crash/runs/localization");Directory.CreateDirectory(diagnostic);
        Environment.SetEnvironmentVariable("TRUCKRADIO_DIAGNOSTIC_DIR",diagnostic);
        var app=new System.Windows.Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary {Source=new Uri("/TruckRadio.Desktop;component/Theme.xaml",UriKind.Relative)});
        RunDiagnostics.Install(app.Dispatcher);
        var checks=new List<string>();
        void Check(bool value,string description) {if(!value)throw new InvalidOperationException(description);checks.Add(description);}
        app.Startup+=async (_,_)=> {
            RadioViewModel? vm=null;
            var windows=new List<Window>();
            try {
                var ui=UiText.Current;string preferences=Path.Combine(run,"preferences");
                ui.Configure(preferences,new CultureInfo("ru-RU"));Check(ui.Language=="ru","Russian Windows defaults to Russian");
                ui.Configure(preferences,new CultureInfo("de-DE"));Check(ui.Language=="en","Other Windows languages default to English");
                ui.Language="ru";ui.Configure(preferences,new CultureInfo("en-US"));Check(ui.Language=="ru","Saved manual choice overrides Windows language");
                File.WriteAllText(Path.Combine(preferences,"ui-language.json"),"{broken");
                ui.Configure(preferences,new CultureInfo("en-US"));Check(ui.Language=="en","Damaged preference safely falls back to Windows language");
                File.WriteAllText(Path.Combine(preferences,"ui-language.json"),"{\"language\":\"zz\"}");
                ui.Configure(preferences,new CultureInfo("ru-RU"));Check(ui.Language=="ru","Unsupported saved language safely falls back");
                string settings=Path.Combine(run,"legacy-settings");var store=new DesktopSettingsStore(settings);
                store.Save(DesktopSettings.Defaults());byte[] legacy=File.ReadAllBytes(store.FilePath);
                var audio=new FakePlayer();vm=new RadioViewModel(root,p=>new(p,_=>audio),store,diagnosticAccess:true);
                await vm.InitializeAsync();Check(vm.Ready,"Existing settings and catalogue load in localized player");
                var main=new MainWindow {DataContext=vm};windows.Add(main);
                using var shortcuts=new ShortcutController(new FakeShortcuts(),null,_=>{});
                var catalog=new AuxiliaryWindow(PlayerPanel.Catalog,vm,shortcuts);windows.Add(catalog);
                var settingsWindow=new AuxiliaryWindow(PlayerPanel.Settings,vm,shortcuts);windows.Add(settingsWindow);
                var shortcutWindow=new AuxiliaryWindow(PlayerPanel.Shortcuts,vm,shortcuts);windows.Add(shortcutWindow);
                var hud=new RadioHudWindow();windows.Add(hud);hud.UpdateReadout(null,"",null);
                var selector=(ComboBox)settingsWindow.FindName("LanguageSelector");
                await Flush();Layout(main);Layout(settingsWindow);Layout(catalog);Layout(shortcutWindow);
                Check(settingsWindow.Title=="Настройки"&&selector.SelectedValue?.ToString()=="ru","Settings open in Russian with the current selection");
                Check(((TextBlock)hud.FindName("StationText")).Text=="Радио выключено","HUD starts in Russian");
                Capture(main,Path.Combine(run,"player-ru.png"));Capture(settingsWindow,Path.Combine(run,"settings-ru.png"));
                vm.Selected=vm.Visible.First(row=>row.Entry.Playable);vm.TuneCommand.Execute(null);
                for(int i=0;i<200&&vm.Busy;i++)await Task.Delay(10);
                Check(vm.Current is {PlayRequested:true},"Playback is active using an offline fake audio sink");
                var before=vm.Current;int actions=audio.Actions,disposals=audio.Disposals;
                string filter=vm.Filter,station=vm.StationTitle;var favorites=vm.FavoriteStationIds.ToArray();
                legacy=File.ReadAllBytes(store.FilePath);
                // Drive the actual settings control, not the service, while all panels exist.
                selector.SelectedValue="en";await Flush();
                Check(ui.Language=="en","Settings selector changes the language immediately");
                Check(settingsWindow.Title=="Settings"&&catalog.Title=="Stations"&&shortcutWindow.Title=="Keyboard shortcuts","All existing panel titles update immediately");
                Check(((TextBlock)main.FindName("PlaybackStatusText")).Text=="Connecting / switching","Existing playback status updates without another state event");
                Check(((TextBlock)hud.FindName("StationText")).Text=="Radio off"&&((TextBlock)hud.FindName("ModeText")).Text=="Manual","Existing HUD updates without a telemetry event");
                Check(vm.Current!.EventOrder==before!.EventOrder&&vm.Current.Generation==before.Generation&&vm.Current.StationId==before.StationId&&vm.Current.PlayRequested
                    &&audio.Actions==actions&&audio.Disposals==disposals,"Changing language dispatches no playback actions and preserves the audio session");
                Check(vm.Filter==filter&&vm.StationTitle==station&&vm.FavoriteStationIds.SequenceEqual(favorites),"Filter IDs, station names and favorites stay unchanged");
                Check(File.ReadAllBytes(store.FilePath).SequenceEqual(legacy),"Language uses a separate preference file without changing player preferences");
                Check(!Regex.IsMatch(((TextBlock)main.FindName("ReceptionText")).Text,"[А-Яа-яЁё]"),"Reception status is in English");
                foreach(var w in windows)Layout(w);
                Check(Visuals(selector).OfType<TextBlock>().Any(t=>t.Text=="English"),"Language selector displays the readable language name");
                Check(Visuals((DependencyObject)catalog.Content).OfType<TextBlock>().Any(t=>t.Text=="All stations"),"Filter display translates while the canonical selection is preserved");
                Check(Visuals((DependencyObject)shortcutWindow.Content).OfType<TextBlock>().Any(t=>t.Text=="Previous station"),"Existing shortcut action labels update");
                Check(Visuals((DependencyObject)shortcutWindow.Content).OfType<TextBox>().Where(t=>t.DataContext is ShortcutRow).All(t=>t.Text=="Press a shortcut"),"Shortcut capture placeholders update to English");
                Capture(main,Path.Combine(run,"player-en.png"));Capture(settingsWindow,Path.Combine(run,"settings-en.png"));
                Capture(catalog,Path.Combine(run,"stations-en.png"));Capture(shortcutWindow,Path.Combine(run,"shortcuts-en.png"));
                string originalName="Настройки";
                var row=new StationRow(vm.Visible[0].Entry with {Name=originalName},true,80,true);
                var display=new TextBlock {DataContext=row};display.SetBinding(TextBlock.TextProperty,(System.Windows.Data.MultiBinding)new LocExtension {Path="DisplayName"}.ProvideValue(null!));
                await Flush();Check(display.Text=="Playing · "+originalName,"Russian station names are preserved even when identical to UI text");
                hud.UpdateReadout(before!,originalName,80);Check(((TextBlock)hud.FindName("StationText")).Text==originalName,"HUD preserves station names");
                hud.UpdateReadout(before!,vm.StationTitle,80);Capture(hud,Path.Combine(run,"radio-hud-en.png"));
                string notice=ui.Translate("Пути сохранены и проверены. Можно установить телеметрию. ETS2 1.62 · версия не проверена на практике. Совместимость подтвердится при получении телеметрии.");
                Check(!Regex.IsMatch(notice,"[А-Яа-яЁё]"),"Compound connection and version messages fully translate");
                Check(ui.Translate("Журнал: C:/Игры/Настройки/log.jsonl")=="Log: C:/Игры/Настройки/log.jsonl","User paths in error messages remain verbatim");
                Check(ui.Translate("ETS2 · ближайшая зона: Настройки · q 0.100")=="ETS2 · nearest area: Настройки · q 0.100","Catalogue city names remain verbatim");
                foreach(var p in Directory.GetFiles(Path.Combine(root,"src/TruckRadio.Desktop"),"*.xaml"))
                    foreach(Match match in Regex.Matches(File.ReadAllText(p),"local:Loc Text='([^']+)'"))
                        Check(ui.HasTranslation(match.Groups[1].Value),"Translation exists: "+match.Groups[1].Value);
                ui.Language="ru";await Flush();Check(settingsWindow.Title=="Настройки"&&vm.Current!.EventOrder==before!.EventOrder&&vm.Current.Generation==before.Generation&&audio.Actions==actions&&audio.Disposals==disposals,"Switching back also preserves playback");
                ui.Configure(preferences,new CultureInfo("en-US"));Check(ui.Language=="ru","Choice survives a fresh preference load");
                string blocked=Path.Combine(run,"not-a-directory");File.WriteAllText(blocked,"fixture");ui.Configure(blocked,new CultureInfo("ru-RU"));ui.Language="en";
                Check(ui.Language=="en"&&ui.PersistenceNotice.Length>0,"Unwritable preferences keep the chosen UI language and show a notice");
                File.WriteAllText(Path.Combine(run,"verification.json"),JsonSerializer.Serialize(new {passed=true,checks,physicalAudio=false,liveGame=false},new JsonSerializerOptions {WriteIndented=true}));
                Console.WriteLine($"PASS {checks.Count} localization checks");
            }
            catch(Exception error) {Console.Error.WriteLine(error);Environment.ExitCode=1;}
            finally {
                foreach(var w in windows.Where(w=>w is not MainWindow))w.Close();
                if(vm is not null)await vm.CloseAsync();
                app.Shutdown(Environment.ExitCode);
            }
        };
        return app.Run();
    }
    private static Task Flush()=>System.Windows.Application.Current.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle).Task;
    private static void Layout(Window window) {if(window.Content is FrameworkElement content){double width=window.Width-(window is RadioHudWindow?0:36),height=window.Height-(window is RadioHudWindow?0:64);content.Measure(new Size(width,height));content.Arrange(new Rect(0,0,width,height));content.UpdateLayout();}}
    private static IEnumerable<DependencyObject> Visuals(DependencyObject item) {yield return item;for(int i=0;i<VisualTreeHelper.GetChildrenCount(item);i++)foreach(var child in Visuals(VisualTreeHelper.GetChild(item,i)))yield return child;}
    private static void Capture(Window window,string path) {
        Layout(window);var content=(FrameworkElement)window.Content;
        var drawing=new DrawingVisual();
        using(var context=drawing.RenderOpen()) {
            context.DrawRectangle((Brush)System.Windows.Application.Current.Resources["CanvasBrush"],null,new Rect(0,0,window.Width,window.Height));
            double inset=window is RadioHudWindow?0:16;
            context.DrawRectangle(new VisualBrush(content) {Stretch=Stretch.Fill},null,new Rect(inset,inset,content.ActualWidth,content.ActualHeight));
        }
        var image=new RenderTargetBitmap((int)window.Width,(int)window.Height,96,96,PixelFormats.Pbgra32);image.Render(drawing);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(path);encoder.Save(file);
    }
    private sealed class FakeShortcuts:IShortcutRegistration {public bool Register(int id,ShortcutGesture gesture)=>true;public bool Unregister(int id)=>true;}
    private sealed class FakePlayer:IAudioPlayer {
        public int Actions,Disposals;
        public Task ApplyAsync(AudioAction action){Actions++;return Task.CompletedTask;}
        public Task FlushAsync()=>Task.CompletedTask;
        public IReadOnlyList<AudioFeedback> DrainFeedback()=>[];
        public AudioStatus Status=>new(0,null,0,0,0,0,false);
        public PcmSnapshot? Capture=>null;
        public ValueTask DisposeAsync(){Disposals++;return ValueTask.CompletedTask;}
    }
}

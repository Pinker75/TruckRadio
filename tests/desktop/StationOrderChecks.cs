using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TruckRadio.Application;
using TruckRadio.Desktop;
using TruckRadio.Domain;
using TruckRadio.Telemetry;

internal static partial class Program
{
    private static async Task StationOrderChecks()
    {
        Directory.CreateDirectory(lab);
        var endpoint=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);
        using var writer=new LabPublisher(endpoint);
        var fake=new FakePlayer();RadioSession? session=null;long now=0,sample=0;
        var vm=new RadioViewModel(root,p=>session=LabSession(p,_=>fake,endpoint:endpoint,milliseconds:()=>now),liveEndpoint:endpoint);
        bool Sorted(IEnumerable<StationRow> rows) {
            var values=rows.ToArray();
            return values.Zip(values.Skip(1)).All(pair=>pair.First.Signal>pair.Second.Signal||
                pair.First.Signal==pair.Second.Signal&&StringComparer.CurrentCultureIgnoreCase.Compare(pair.First.Name,pair.Second.Name)<=0);
        }
        async Task Frame(WorldPosition point) {now+=100;writer.Publish(++sample,point.X,point.Z);await vm.TickAsync();}
        try {
            await vm.InitializeAsync();
            var a=session!.Map.Cities.First(c=>c.GameName=="strasbourg"&&c.RegionId=="ets2:region:france");
            var b=session.Map.Cities.First(c=>c.GameName=="stuttgart"&&c.RegionId=="ets2:region:germany-bw");
            var left=new WorldPosition(a.X*.8+b.X*.2,a.Z*.8+b.Z*.2);
            var right=new WorldPosition(a.X*.2+b.X*.8,a.Z*.2+b.Z*.8);
            for(int i=0;i<3;i++)await Frame(left);
            Assert(vm.Visible.Count>2&&Sorted(vm.Visible),"station list starts with strongest exact signal and alphabetic ties");
            var rising=vm.Visible.First(r=>r.Entry.RegionId==b.RegionId);
            var rightIds=StationReception.Eligible(CoverageCalculator.Evaluate(right,session.Map.Cities,session.Map.Regions,session.Map.Stations));
            var chosen=vm.Visible.First(r=>r.Entry.RegionId==a.RegionId&&rightIds.Contains(r.Entry.Id));vm.Selected=chosen;
            int previousRank=vm.Visible.ToList().IndexOf(rising);
            Assert(rising.Signal<chosen.Signal,"border fixture starts with weaker German reception");
            for(int i=0;i<3;i++)await Frame(right);
            Assert(Sorted(vm.Visible)&&vm.Visible.ToList().IndexOf(rising)<previousRank,"station rises in the list as its reception becomes stronger while driving");
            Assert(vm.Visible.Contains(rising)&&ReferenceEquals(vm.Selected,chosen)&&fake.Actions.All(action=>action.Kind!=AudioActionKind.Play),"resorting reuses rows and selection without starting playback");
            vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);
            fake.Feedback.Enqueue(new(vm.Current!.Generation,AudioFeedbackKind.Playing));await Frame(right);
            Assert(vm.Visible[0].Entry.Id==chosen.Entry.Id&&vm.Visible[0].IsPlaying&&vm.Visible[0].Signal<rising.Signal,"playing station is pinned above stronger candidates");
            Assert(vm.Visible.Count(r=>r.IsPlaying)==1&&vm.Visible.Select(r=>r.Entry.Id).Distinct().Count()==vm.Visible.Count,"pinning never duplicates the playing row");
            vm.Selected=rising;long generation=vm.Current!.Generation;int plays=fake.Actions.Count(action=>action.Kind==AudioActionKind.Play);
            await Frame(left);await Frame(right);
            Assert(vm.Visible[0].Entry.Id==chosen.Entry.Id&&ReferenceEquals(vm.Selected,rising)&&vm.Current.Generation==generation&&fake.Actions.Count(action=>action.Kind==AudioActionKind.Play)==plays,"selection and driving cannot change the pinned playing station or restart its stream");
            Assert(Sorted(vm.Visible.Skip(1)),"all unpinned rows retain signal ordering");
            vm.Search="NO_MATCH_STATION_ORDER";await vm.FilterAsync(false);
            Assert(vm.Visible.Count==1&&vm.Visible[0].IsPlaying,"playing row remains visible when search excludes its name");
            vm.Search="";vm.Filter="Избранные";await vm.FilterAsync(false);
            Assert(vm.Visible.Count==1&&vm.Visible[0].IsPlaying&&!vm.Visible[0].Favorite,"nonfavorite playing row remains pinned in favorites view");
            vm.Filter="Доступные станции";await vm.FilterAsync(false);
            var window=new AuxiliaryWindow(PlayerPanel.Catalog,vm,null);
            try {
                foreach(var theme in new[]{"Dark"}) {
                    var content=(FrameworkElement)window.Content;
                    content.Measure(new Size(668,456));content.Arrange(new Rect(0,0,668,456));content.UpdateLayout();
                    var list=(ListBox)window.FindName("StationsList");list.UpdateLayout();
                    var item=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);item.ApplyTemplate();
                    var border=(Border)item.Template.FindName("StationItem",item);
                    Assert(((SolidColorBrush)border.Background).Color==((SolidColorBrush)Application.Current.Resources["HoverBrush"]).Color&&
                        ((SolidColorBrush)border.BorderBrush).Color==((SolidColorBrush)Application.Current.Resources["AccentBrush"]).Color&&
                        System.Windows.Automation.AutomationProperties.GetItemStatus(item)=="Сейчас играет"&&vm.Visible[0].DisplayName.StartsWith("Играет · "),"playing row has full-row highlight and text status in "+theme);
                    var bitmap=new RenderTargetBitmap(668,456,96,96,PixelFormats.Pbgra32);
                    var background=new DrawingVisual();using(var drawing=background.RenderOpen())drawing.DrawRectangle(window.Background,null,new Rect(0,0,668,456));
                    bitmap.Render(background);bitmap.Render(content);
                    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var output=File.Create(Path.Combine(lab,"station-order-"+theme+".png"));encoder.Save(output);
                }
            } finally {window.Close();}
            for(int i=0;i<3;i++)await Frame(new(2_000_000,2_000_000));
            Assert(vm.Visible.Count==1&&vm.Visible[0].IsPlaying&&vm.Visible[0].Signal==0,"playing row remains a zero-signal marker after leaving coverage");
            Assert(vm.Current!.Generation==generation&&fake.Actions.Count(action=>action.Kind==AudioActionKind.Play)==plays,"pinning outside coverage never starts a new stream");
            for(int i=0;i<3;i++)await Frame(right);
            vm.Search="NO_MATCH_STATION_ORDER";await vm.FilterAsync(false);
            vm.StopCommand.Execute(null);await Until(()=>!vm.Busy);await Frame(right);
            Assert(vm.Visible.Count==0&&!vm.Current!.PlayRequested,"Stop removes pinned exception and restores search filtering");
            vm.Search="";await vm.FilterAsync(false);
            Assert(vm.Visible.All(r=>!r.IsPlaying)&&Sorted(vm.Visible),"after Stop all rows return to normal signal order");
        } finally {await vm.CloseAsync();}
    }
}

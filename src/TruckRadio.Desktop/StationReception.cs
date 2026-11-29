using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using TruckRadio.Domain;

namespace TruckRadio.Desktop;

public static class StationReception
{
    public static double Percent(double q)
    {
        if(!double.IsFinite(q)||q<0)throw new ArgumentOutOfRangeException(nameof(q));
        return 100*ReceptionCalculator.Signal(q);
    }
    public static HashSet<string> Eligible(CoverageResult coverage)
    {
        return coverage.AvailableStations.Where(s=>coverage.ForStation(s) is {} reception&&Percent(reception.Q)>0).Select(s=>s.Id).ToHashSet(StringComparer.Ordinal);
    }
}

/// <summary>Only display interpolation. Neither coverage nor audio receives the animated value.</summary>
public sealed class SmoothSignalBar:ProgressBar
{
    public static readonly DependencyProperty TargetProperty=DependencyProperty.Register(nameof(Target),typeof(double?),typeof(SmoothSignalBar),new PropertyMetadata(null,Changed));
    public double? Target {get=>(double?)GetValue(TargetProperty);set=>SetValue(TargetProperty,value);}
    private static void Changed(DependencyObject sender,DependencyPropertyChangedEventArgs args)
    {
        var bar=(SmoothSignalBar)sender;double current=bar.Value;bar.BeginAnimation(ValueProperty,null);
        if(args.NewValue is not double target){bar.Value=0;return;}
        target=Math.Clamp(target,0,100);bar.Value=target;
        bar.BeginAnimation(ValueProperty,new DoubleAnimation(current,target,TimeSpan.FromMilliseconds(400)){
            EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop
        },HandoffBehavior.SnapshotAndReplace);
    }
}

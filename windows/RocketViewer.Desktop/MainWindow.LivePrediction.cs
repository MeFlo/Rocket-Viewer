using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RocketViewer;

public partial class MainWindow
{
    private LivePrediction? _prediction;
    private JsonObject[]? _predictionRows;
    private readonly Dictionary<string,(string? Match,int Playlist,int Time,int? Margin,bool Overtime,LiveEstimate Estimate)> _estimates = new();

    private void DrawLiveComparison(bool ownLive,JsonObject? ownState,string? ownMatch,
        bool otherLive,JsonObject? otherState,string otherSlot)
    {
        if (!ownLive && !otherLive)
        {
            OwnForecast.Visibility=OtherForecast.Visibility=OwnComparison.Visibility=OtherComparison.Visibility=Visibility.Collapsed;
            return;
        }
        if (_predictionRows != _phaseGames)
        {
            _predictionRows = _phaseGames;
            _prediction = new LivePrediction(_phaseGames);
            _estimates.Clear();
        }
        DrawEstimate(ownLive,ownState,ownMatch,_settings.Player,OwnComparison,OwnForecast,OwnChance);
        DrawEstimate(otherLive,otherState,GameCapture.Str(_other,"matchGuid"),otherSlot,OtherComparison,OtherForecast,OtherChance);
    }

    private void DrawEstimate(bool active,JsonObject? state,string? match,string slot,TextBlock comparison,TextBlock forecast, ProgressBar bar)
    {
        var game = state?["Game"] as JsonObject;
        var player = FindPlayer(state,slot);
        var team = GameCapture.Integer(player,"TeamNum");
        bool overtime = GameCapture.Flag(game,"bOvertime");
        var time = GameCapture.Integer(game,"TimeSeconds");
        if (!active || team is not (0 or 1) || GameCapture.Flag(game,"bHasWinner") ||
            GameCapture.Integer(game,"PlaylistId") is not int playlist ||
            _settings.VerifiedPlaylists.GetValueOrDefault(playlist) is "training" or "freeplay" ||
            time is null or <0 || (!overtime && time>300))
        {
            comparison.Visibility=forecast.Visibility=Visibility.Collapsed;
            return;
        }
        int remaining = overtime ? 0 : time.Value;
        int? margin = LiveMatchState.TeamScore(state,team.Value) - LiveMatchState.TeamScore(state,1-team.Value);
        if (!_estimates.TryGetValue(slot,out var cache) ||
            (cache.Match,cache.Playlist,cache.Time,cache.Margin,cache.Overtime) != (match,playlist,remaining,margin,overtime))
        {
            cache = (match,playlist,remaining,margin,overtime,_prediction!.Calculate(slot,playlist,match,remaining,margin,overtime));
            _estimates[slot]=cache;
        }
        var estimate = cache.Estimate;
        var differences = new List<string>();
        void Compare(string field,string label,double? average,string format)
        {
            if (average is double mean && GameCapture.Integer(player,field) is int value)
                differences.Add(label+" "+(value-mean).ToString(format));
        }
        Compare("Score","Pkt.",estimate.Points,"+0;-0;0");
        Compare("Shots","Schüsse",estimate.Shots,"+0.0;-0.0;0");
        Compare("Saves","Paraden",estimate.Saves,"+0.0;-0.0;0");
        comparison.Text = differences.Count>0 ? "vs. Ø   "+string.Join("  ·  ",differences) :
            estimate.Matches < 5 ? $"Leistungsvergleich · {estimate.Matches}/5 vollständige Spiele" : "Leistungswerte fehlen";
        comparison.ToolTip = $"Differenz zum zeitanteiligen Durchschnitt aus bis zu {estimate.Matches} Spielen derselben Playlist. " +
            "Nach der halben Spielzeit wird mit der Hälfte des üblichen Endwerts verglichen.";
        comparison.Visibility = !_simulation && !overtime && remaining<=270 ? Visibility.Visible : Visibility.Collapsed;
        if (estimate.Percent is not int percent)
        {
            forecast.Visibility = Visibility.Collapsed;
            return;
        }
        bool animate = forecast.Visibility == Visibility.Visible && SystemParameters.ClientAreaAnimation;
        forecast.Visibility = Visibility.Visible;
        string basis = estimate.Similar switch { 0=>"Modell", 1=>"Modell + 1 Spiel", _=>$"Modell + {estimate.Similar} Spiele" };
        forecast.Text = $"Siegchance ≈ {percent} %  ·  {basis}";
        bar.ToolTip = forecast.ToolTip = "Schätzung aus Tordifferenz und Restzeit. Bei Gleichstand startet das Modell bei 50 %. " +
            $"Das Modell zählt wie {LiveEstimate.ModelWeight} Spiele. Dazu kommen {estimate.Wins} Siege aus {estimate.Similar} eigenen Partien derselben Playlist " +
            (overtime ? "mit Verlängerung." : "bei gleicher Restzeit und Tordifferenz (ab drei Toren zusammengefasst).");
        bar.Foreground = percent < 40 ? Brushes.IndianRed : percent > 60 ? Brushes.MediumSeaGreen : Brushes.Goldenrod;
        if (bar.Tag is int previous && previous == percent) return;
        bar.Tag = percent;
        double from = bar.Value;
        bar.Value = percent;
        bar.BeginAnimation(ProgressBar.ValueProperty, animate
            ? new DoubleAnimation(from,percent,TimeSpan.FromMilliseconds(280)) { FillBehavior=FillBehavior.Stop }
            : null);
    }

    private void AnimateGoalStats(CaptureRecord record,JsonObject? contact)
    {
        int? team = GameCapture.Integer(record.Data["Scorer"] as JsonObject,"TeamNum");
        LiveGoalTitle.Text = team switch {0=>"Tor für Blau",1=>"Tor für Orange",_=>"Tor"};
        LiveGoalTitle.SetResourceReference(TextBlock.ForegroundProperty,team==1?"SecondaryAccent":"Accent");
        var metrics = new List<string>();
        if (LiveEventFeed.GoalSpeedKmh(record.Data) is double speed) metrics.Add($"{speed:0} km/h");
        if (ShotOrigin.Create(record,contact) is {} shot)
        {
            metrics.Add($"{shot.DistanceMetres:0.0} m");
            metrics.Add($"{shot.AngleDegrees:0}°");
        }
        LiveGoalMetrics.Text = string.Join("   ·   ",metrics);
        LiveGoalMetrics.Visibility = metrics.Count==0 ? Visibility.Collapsed : Visibility.Visible;
        if (!SystemParameters.ClientAreaAnimation) return;
        var slide = new TranslateTransform();
        LiveGoalTitle.RenderTransform=slide;
        slide.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(28,0,TimeSpan.FromMilliseconds(360))
            { EasingFunction=new CubicEase { EasingMode=EasingMode.EaseOut } });
        var grow = new ScaleTransform();
        LiveGoalMetrics.RenderTransform=grow;
        LiveGoalMetrics.RenderTransformOrigin=new Point(0,.5);
        var animation = new DoubleAnimation(.55,1,TimeSpan.FromMilliseconds(520))
            { EasingFunction=new BackEase { Amplitude=.8,EasingMode=EasingMode.EaseOut } };
        grow.BeginAnimation(ScaleTransform.ScaleXProperty,animation);
        grow.BeginAnimation(ScaleTransform.ScaleYProperty,animation);
    }
}

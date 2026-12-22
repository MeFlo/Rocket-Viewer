using System.Windows;

namespace RocketViewer;

public partial class ReplayLab
{
    private (Replay Game, Replay[] Library, Settings Settings, ReplayNames Aliases)? context;
    private readonly Dictionary<(string Path,long Modified,long Size,string Name),ReplayMotion> movement = [];
    private CancellationTokenSource? comparing;
    private double? reviewTime;

    private void ReviewGoal(object sender,RoutedEventArgs e)
    {
        if(reviewTime is not double moment)return;
        Stop();
        Seek.Value=Math.Max(0,moment-5);
        Actors.BringIntoView();
        Toggle(sender,e);
    }

    private async void ShowReview(string name,PitchAnalysis stats)
    {
        comparing?.Cancel();
        if(context is not {} data)return;
        var review=ReplayReview.Create(data.Game,name,data.Library,data.Settings,data.Aliases);
        PersonalTitle.Text=name;
        PersonalReview.Text=TeamTitle.Text=TeamReview.Text="";
        ReviewJump.Visibility=Visibility.Collapsed;
        reviewTime=null;
        if(review==null)
        {
            ReviewBasis.Text="Dieser Name lässt sich im Spielbericht keinem eindeutigen Spieler zuordnen.";
            return;
        }

        TeamTitle.Text=review.Current.Player.Team==0?"Team Blau":"Team Orange";
        var prior=new List<ReplayMotion>();
        var now=ReplayMotion.From(stats);
        var count=review.Previous.Length;
        string basis=count>=3
            ? $"Die letzten {count} früheren {review.Current.Size}v{review.Current.Size}-Spiele von {name} · Teamwerte jeweils von der Seite dieses Spielers"
            : $"Nur dieses Spiel · {count} passende frühere Replays. Für einen Vergleich sind mindestens drei derselben Teamgröße nötig.";
        void Render()
        {
            var text=review.Describe(now,prior);
            PersonalReview.Text=text.Player;
            TeamReview.Text=text.Team;
            if(text.Frame is int index && frames.FirstOrDefault(f=>f.Index>=index) is {} goal)
            {
                reviewTime=goal.Time;
                ReviewJump.Content=$"Gegentor bei {TimeSpan.FromSeconds(goal.Time):mm\\:ss} in 2D ansehen";
                ReviewJump.Visibility=Visibility.Visible;
            }
        }
        ReviewBasis.Text=basis;
        Render();
        if(count<3)return;
        using var request=new CancellationTokenSource();
        comparing=request;
        try
        {
            ReviewBasis.Text=basis+" · Bewegungsdaten werden verglichen …";
            foreach(var side in review.Previous)
            {
                var game=side.Game;
                var key=(game.Path,game.Modified,game.Size,side.Player.Name);
                if(!movement.TryGetValue(key,out var summary))
                {
                    await decoder.WaitAsync(request.Token);
                    try
                    {
                        summary=await Task.Run(()=>{
                            var file=new FileInfo(game.Path);
                            if(!file.Exists || file.Length!=game.Size || file.LastWriteTimeUtc.Ticks!=game.Modified)return null;
                            var samples=ReplayFrames.Read(game,request.Token);
                            return ReplayMotion.From(new PitchAnalysis(samples,side.Player.Name));
                        },request.Token);
                    }
                    catch(Exception ex) when(ex is not (OperationCanceledException or OutOfMemoryException))
                    {
                        // A missing or unreadable older replay must not prevent the current review.
                        continue;
                    }
                    finally { decoder.Release(); }
                    request.Token.ThrowIfCancellationRequested();
                    if(summary==null)continue;
                    movement[key]=summary;
                }
                prior.Add(summary);
            }
            request.Token.ThrowIfCancellationRequested();
            ReviewBasis.Text=basis+$" · {prior.Count} mit Bewegungsdaten";
            Render();
        }
        catch(OperationCanceledException) when(request.IsCancellationRequested) { }
        finally { if(comparing==request)comparing=null; }
    }
}

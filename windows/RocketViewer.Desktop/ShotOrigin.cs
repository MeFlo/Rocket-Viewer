using System.Text.Json.Nodes;

namespace RocketViewer;

internal sealed record ShotOrigin(string Match, DateTimeOffset At, double X, double Y, int Team, string? Slot, double? Speed = null)
{
    internal (double X, double Y) TowardsRight => Team == 0 ? (X, Y) : (1 - X, 1 - Y);

    private double Forward => (1 - TowardsRight.X) * 102.4;
    private double Lateral => Math.Abs(TowardsRight.Y - .5) * 81.92;
    internal double DistanceMetres => Math.Sqrt(Forward * Forward + Lateral * Lateral);
    internal double AngleDegrees => Math.Atan2(Lateral, Forward) * 180 / Math.PI;

    internal static ShotOrigin? Create(CaptureRecord goal, JsonObject? contact)
    {
        if (goal.MatchGuid is not string match || !DateTimeOffset.TryParse(goal.At,out var at) ||
            goal.Data["Scorer"] is not JsonObject scorer || GameCapture.Integer(scorer,"TeamNum") is not (0 or 1) ||
            contact?["X"] is not JsonValue a || !a.TryGetValue<double>(out var x) ||
            contact["Y"] is not JsonValue b || !b.TryGetValue<double>(out var y) ||
            !double.IsFinite(x) || !double.IsFinite(y)) return null;
        return new(match,at,Math.Clamp(.5+y/10240,0,1),Math.Clamp(.5-x/8192,0,1),
            GameCapture.Integer(scorer,"TeamNum")!.Value,GameCapture.Str(scorer,"PlayerSlot"), LiveEventFeed.GoalSpeedKmh(goal.Data));
    }

    internal static IEnumerable<ShotOrigin> Extract(IEnumerable<CaptureRecord> events)
    {
        CaptureRecord? hit=null;
        foreach(var item in events)
        {
            if(item.Event=="BallHit") hit=item;
            if(item.Event is "RoundStarted" or "GoalReplayStart" or "MatchDestroyed") hit=null;
            if(item.Event!="GoalScored" || !LiveEventFeed.IsGoal(item.Data))continue;
            if(Create(item,GoalHeatmapData.ShotContact(item,hit)) is {} point)yield return point;
            hit=null;
        }
    }

    internal static ShotOrigin[] Unique(IEnumerable<ShotOrigin> points)
    {
        var result=new List<ShotOrigin>();
        foreach(var group in points.GroupBy(p=>(p.Match,p.Team)))
        {
            ShotOrigin? last=null;
            foreach(var p in group.OrderBy(p=>p.At))
            {
                if(last!=null && (p.At-last.At).TotalSeconds<4)
                {
                    if(last.Slot==null && p.Slot!=null)result[^1]=p;
                    continue;
                }
                result.Add(p);
                last=p;
            }
        }
        return result.ToArray();
    }
}

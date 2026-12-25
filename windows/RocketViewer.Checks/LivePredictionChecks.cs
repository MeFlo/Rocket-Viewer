using System.Text.Json;
using System.Text.Json.Nodes;
using RocketViewer;

internal static class LivePredictionChecks
{
    internal static void Run()
    {
        static JsonObject Row(int id, bool won, int side)
        {
            var winner = won ? side : 1-side;
            object Goal(int team,int clock) => new { @event="GoalScored",clock,data=new {Scorer=new {TeamNum=team}} };
            return JsonNode.Parse(JsonSerializer.Serialize(new
            {
                id = id.ToString(), player="spieler1",category="casual",playlist=2,origin="live",done=true,
                result=won?"Sieg":"Niederlage", stats=new {TeamNum=side,Score=400,Shots=4,Saves=2},
                finalScore=winner==0 ? new[]{2,1} : new[]{1,2},
                events=new object[]{Goal(side,240),Goal(1-side,90),Goal(winner,30),new {@event="MatchEnded",clock=0}}
            }))!.AsObject();
        }
        var matches=Enumerable.Range(0,10).Select(i=>Row(i,i<8,i%2)).ToList();
        matches.Add(Row(0,true,0)); // duplicate recording
        var gap=Row(10,true,0);gap["gaps"]=1;matches.Add(gap);
        var unknown=Row(11,true,0);unknown["result"]="Offen";matches.Add(unknown);
        var model=new LivePrediction(matches);
        var half=model.Calculate("spieler1",2,null,150,1,false);
        if (half is not { Similar:10,Wins:8,Percent:76,Points:200,Shots:2,Saves:1 })
            throw new Exception("Historische Siegchance oder zeitanteiliger Schnitt falsch.");
        if (model.Calculate("spieler1",2,"0",150,1,false) is not {Similar:9,Wins:7,Percent:74} ||
            model.Calculate("spieler1",2,null,60,1,false).Similar!=0 ||
            model.Calculate("spieler1",2,null,60,0,false).Similar!=10 ||
            model.Calculate("spieler1",2,null,0,0,true).Similar!=0 ||
            model.Calculate("spieler2",2,null,150,1,false).Similar!=0 ||
            model.Calculate("spieler1",10,null,150,1,false).Similar!=0)
            throw new Exception("Spielzeit, aktuelles Spiel oder Playlist bei der Prognose vermischt.");
        var paired = matches.ToList();
        foreach (var first in matches.Take(7))
        {
            var second = first.DeepClone().AsObject();
            second["player"]="spieler2";
            second["stats"]!["Score"]=100;
            if (first == matches[6])
            {
                second["stats"]!["TeamNum"]=1;
                second["result"]="Niederlage";
            }
            paired.Add(second);
        }
        var combined = new LivePrediction(paired);
        var one = combined.Calculate("spieler1",2,null,150,1,false,true);
        var two = combined.Calculate("spieler2",2,null,150,1,false,true);
        if (one is not {Similar:6,Wins:6,Points:200} || two is not {Similar:6,Wins:6,Points:50} ||
            one.Percent != two.Percent || combined.Calculate("spieler1",2,null,150,1,false) != half ||
            combined.Calculate("spieler2",2,"0",150,1,false,true).Similar != 5)
            throw new Exception("Gemeinsame Prognose oder persönliche Vergleichswerte falsch.");
        var duelA = combined.Calculate("spieler1",2,null,150,1,false,false);
        var duelB = combined.Calculate("spieler2",2,null,150,-1,false,false);
        if (duelA is not {Similar:1,Wins:1} || duelB is not {Similar:1,Wins:0} ||
            duelA.Percent + duelB.Percent != 100 || duelA.Percent <= duelB.Percent)
            throw new Exception("Duellprognose nicht komplementär.");
        var empty = new LivePrediction([]);
        int? Forecast(int seconds,int? lead,bool ot=false) => empty.Calculate("spieler1",2,null,seconds,lead,ot).Percent;
        if (Forecast(300,0)!=50 || Forecast(0,0,true)!=50 || Forecast(100,null)!=null ||
            Forecast(120,1)+Forecast(120,-1)!=100 || Forecast(0,1)!=99 || Forecast(0,-1)!=1 ||
            !(Forecast(20,1)>Forecast(120,1) && Forecast(120,1)>Forecast(300,1) &&
              Forecast(120,2)>Forecast(120,1) && Forecast(120,1)>50))
            throw new Exception("Prognose ohne Historie berücksichtigt Spielstand und Restzeit nicht.");
        if (!(LiveEstimate.Chance(0,150,false,10,10)>LiveEstimate.Chance(0,150,false,1,1) &&
              LiveEstimate.Chance(0,150,false,1,1)>50 && LiveEstimate.Chance(0,150,false,0,1)<50))
            throw new Exception("Persönliche Ergebnisse falsch gewichtet.");
        var missing=Row(12,true,1);
        missing["events"]![0]!.AsObject().Remove("clock");
        if (new LivePrediction([missing]).Calculate("spieler1",2,null,150,1,false).Similar!=0)
            throw new Exception("Unvollständige Torzeiten in die Prognose übernommen.");
        var extra=Row(13,true,1);
        extra["events"]![2]!["overtime"]=true;
        var overtime=new LivePrediction([extra]);
        if (overtime.Calculate("spieler1",2,null,0,0,true) is not {Similar:1,Wins:1} ||
            overtime.Calculate("spieler1",2,null,20,0,false) is not {Similar:1,Matches:0})
            throw new Exception("Verlängerung als reguläre Spielzeit gewertet.");
        var mixed=Row(14,false,0);
        mixed["origin"]="live+replay";
        mixed["liveDone"]=true;
        mixed["liveScore"]=mixed["finalScore"]!.DeepClone();
        mixed["liveStats"]=mixed["stats"]!.DeepClone();
        mixed["liveResult"]="Niederlage";
        mixed["result"]="Sieg";
        mixed["stats"]!["TeamNum"]=1;
        if (new LivePrediction([mixed]).Calculate("spieler1",2,null,150,1,false) is not {Similar:1,Wins:0})
            throw new Exception("Replay-Werte mit der Live-Prognose vermischt.");
    }
}

using System.Text.Json.Nodes;
using RocketViewer;

internal static class ApiStatsChecks
{
    internal static void Run()
    {
        var events = new JsonArray();
        void Add(double time,string kind,JsonObject data,double? clock=null,bool overtime=false,bool replay=false)
        {
            events.Add(new JsonObject {
                ["at"]=DateTimeOffset.UnixEpoch.AddSeconds(time).ToString("O"), ["event"]=kind,
                ["data"]=data, ["clock"]=clock, ["overtime"]=overtime, ["replay"]=replay
            });
        }
        void Hit(double t,int side,int y,double? clock,bool overtime=false,bool replay=false)
        {
            var players=new JsonArray(new JsonObject {["PlayerSlot"]="spieler1",["TeamNum"]=1});
            if(side==0)players.Clear();
            if(side!=1)players.Add(new JsonObject{["TeamNum"]=0});
            Add(t,"BallHit",new JsonObject{["Players"]=players,["Ball"]=new JsonObject{
                ["Location"]=new JsonObject{["X"]=0,["Y"]=y,["Z"]=92}}},clock,overtime,replay);
        }
        var game = new JsonObject {
            ["id"]="abc",["player"]="spieler1",["done"]=true,["events"]=events,
            ["stats"]=new JsonObject{["TeamNum"]=1}
        };
        Add(0,"RoundStarted",new());
        Hit(1,2,0,300);
        Hit(2,1,-2400,277);
        Hit(2.15,0,-2450,277);
        Hit(3,1,-2100,240);
        Hit(4,1,-3100,60);
        Hit(5,1,-3050,56);
        Hit(6,1,4500,40,false,true);
        Hit(7,1,4500,39,true);
        Hit(8,1,4500,null);
        Add(9,"GoalScored",new JsonObject{["Scorer"]=new JsonObject{["TeamNum"]=0}},35);
        Add(10,"GoalScored",new JsonObject{["Scorer"]=new JsonObject{["TeamNum"]=0}},35,true);
        var games=new JsonArray(game,game.DeepClone());
        var s=ApiStatistics.Read(games,"spieler1");
        if(s.Matches!=1 || s.SharedFirst!=1 || s.PersonalFirst!=1 || s.PersonalContested!=2 ||
           s.KickFollow!=1 || s.KickOwn!=1 || s.DuelFollow!=2 || s.DuelOwn!=2 ||
           s.Attack!=4 || s.Defence!=2 || s.Middle!=1 || s.EarlyTouches!=2 || s.LateTouches!=2 ||
           s.LateAgainst!=1 || s.UnknownTime!=1 || s.PressureFor!=1 || s.PressureAgainst!=0 ||
           ApiStatistics.Read(games,"spieler2").Matches!=0)
            throw new Exception("API-Auswertung fehlerhaft");
    }
}

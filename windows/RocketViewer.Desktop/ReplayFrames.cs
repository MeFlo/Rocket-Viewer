using RocketLeagueReplayParser.NetworkStream;

namespace RocketViewer;

internal readonly record struct PitchPoint(double X,double Y,double Z)
{
    public double Distance(PitchPoint other) => Math.Sqrt(Math.Pow(X-other.X,2)+Math.Pow(Y-other.Y,2)+Math.Pow(Z-other.Z,2));
}
internal record ReplayCar(int Id,string Name,int Team,PitchPoint Position,double? Boost,int Shots);
internal record PitchFrame(double Time,int Index,PitchPoint Ball,ReplayCar[] Cars,bool Active,int? LastTouch);

internal static class ReplayFrames
{
    private sealed class Actor
    {
        public string Type="", Name="";
        public int Owner=-1, Team=-1;
        public int Shots;
        public double? Boost;
        public PitchPoint? Position;
    }

    public static PitchFrame[] Read(Replay replay,CancellationToken cancel)
    {
        using var stream=File.OpenRead(replay.Path);
        if(stream.Length>64*1024*1024 || replay.Frames is <=0 or >120000)
            throw new InvalidDataException("Replay zu groß für die lokale Auswertung.");
        var game=RocketLeagueReplayParser.Replay.Deserialize(stream);
        var actors=new Dictionary<int,Actor>();
        var frames=new List<PitchFrame>();
        int? touch=null;
        bool active=false;
        int index=-1;
        foreach(var frame in game.Frames)
        {
            cancel.ThrowIfCancellationRequested();
            index++;
            foreach(var update in frame.ActorStates)
            {
                int id=(int)update.Id;
                if(update.State==ActorStateState.Deleted){actors.Remove(id);continue;}
                if(update.TypeId is uint type) actors[id]=new(){Type=game.Objects[(int)type]};
                if(!actors.TryGetValue(id,out var actor) || update.Properties==null) continue;
                foreach(var field in update.Properties.Values)
                {
                    switch(field.PropertyName)
                    {
                        case "Engine.PlayerReplicationInfo:PlayerName": actor.Name=field.Data as string??""; break;
                        case "TAGame.PRI_TA:MatchShots": actor.Shots=Convert.ToInt32(field.Data); break;
                        case "Engine.PlayerReplicationInfo:Team" when field.Data is ActiveActor team: actor.Team=team.Active?team.ActorId:-1;break;
                        case "Engine.Pawn:PlayerReplicationInfo":
                        case "TAGame.CarComponent_TA:Vehicle":
                            if(field.Data is ActiveActor link)actor.Owner=link.Active?link.ActorId:-1;
                            break;
                        case "TAGame.RBActor_TA:ReplicatedRBState" when field.Data is RigidBodyState body:
                            actor.Position=new(body.Position.X,body.Position.Y,body.Position.Z);break;
                        case "TAGame.CarComponent_Boost_TA:ReplicatedBoost" when field.Data is ReplicatedBoost boost:
                            actor.Boost=boost.BoostAmount*100d/255;break;
                        case "TAGame.CarComponent_Boost_TA:ReplicatedBoostAmount" when field.Data is byte amount:
                            actor.Boost=amount*100d/255;break;
                        case "TAGame.Ball_TA:HitTeamNum":
                            int hit=Convert.ToInt32(field.Data);
                            touch=hit is 0 or 1?hit:null;break;
                        case "TAGame.GameEvent_Soccar_TA:bBallHasBeenHit":
                            active=Convert.ToBoolean(field.Data);
                            if(!active)touch=null;
                            break;
                    }
                }
            }
            if(frames.Count>0 && frame.Time-frames[^1].Time<.045) continue;
            var ball=actors.Values.FirstOrDefault(a=>a.Type.StartsWith("Archetypes.Ball.",StringComparison.Ordinal));
            if(ball?.Position is not PitchPoint pos)continue;
            var cars=new List<ReplayCar>();
            foreach(var (id,car) in actors)
            {
                if(car.Position is not PitchPoint location || !actors.TryGetValue(car.Owner,out var player) || player.Name.Length==0) continue;
                var side=actors.GetValueOrDefault(player.Team)?.Type switch{
                    "Archetypes.Teams.Team0"=>0,"Archetypes.Teams.Team1"=>1,
                    _=>replay.Players.FirstOrDefault(p=>p.Name==player.Name)?.Team??-1};
                if(side<0)continue;
                double? fuel=actors.Values.FirstOrDefault(a=>a.Owner==id && a.Boost!=null)?.Boost;
                cars.Add(new(car.Owner,player.Name,side,location,fuel,player.Shots));
            }
            frames.Add(new(frame.Time,index,pos,cars.ToArray(),active,touch));
        }
        if(!frames.Any(f=>f.Cars.Length>0))throw new InvalidDataException("Keine verwertbaren Fahrzeugpositionen.");
        return frames.ToArray();
    }
}

internal sealed class PitchAnalysis
{
    public double Seconds, Offensive, Air, Control, TouchTime, Empty, Last, Used, FuelTime, Low;
    public readonly List<double> DoubleCommits=[];
    public readonly List<(double Time, double Distance, double Angle)> Shots=[];
    public int Rotations;
    public double Supported, Spacing, UncoveredThreat, Threat;
    public int Aerials, AerialContacts;
    public readonly List<(double X,double Y,bool BlueGoal)> Heat=[];
    public PitchAnalysis(PitchFrame[] frames,string name)
    {
        ReplayCar? previous=null;
        bool aerial=false,contact=false;
        double lastCommit=-5;
        int? lastDefender=null;
        double lastRotation=-5;
        int? shotCount=null;
        for(int i=1;i<frames.Length;i++)
        {
            var f=frames[i];
            var car=f.Cars.FirstOrDefault(c=>c.Name==name);
            var dt=f.Time-frames[i-1].Time;
            if(car!=null)
            {
                if(shotCount is int n && car.Shots==n+1)
                {
                    // A shot is credited after contact. Never use the ball's later position at the goal line.
                    for(int j=i-1;j>=0 && f.Time-frames[j].Time<=4;j--)
                    {
                        var sample=frames[j];
                        if(!sample.Active)break;
                        if(sample.Cars.FirstOrDefault(c=>c.Id==car.Id) is not {} shooter ||
                           shooter.Position.Distance(sample.Ball)>235)continue;
                        double forward=Math.Abs((car.Team==0?5120:-5120)-sample.Ball.Y);
                        double lateral=Math.Abs(sample.Ball.X);
                        Shots.Add((sample.Time,Math.Sqrt(forward*forward+lateral*lateral)/100,Math.Atan2(lateral,forward)*180/Math.PI));
                        break;
                    }
                }
                shotCount=car.Shots;
            }
            if(car==null || !f.Active || dt is <=0 or >.3){previous=null;aerial=false;lastDefender=null;continue;}
            var p=car.Position;
            int sign=car.Team==0?1:-1;
            var allies=f.Cars.Where(c=>c.Team==car.Team).ToArray();
            Seconds+=dt;
            if(sign*p.Y>0)Offensive+=dt;
            if(i%4==0)Heat.Add((Math.Clamp(.5+sign*p.Y/10240,0,1),Math.Clamp(.5-sign*p.X/8192,0,1),false));
            if(f.LastTouch!=null){TouchTime+=dt;if(f.LastTouch==car.Team)Control+=dt;}
            if(allies.Length>1)
            {
                Supported+=dt;
                Spacing+=dt*allies.Where(c=>c.Id!=car.Id).Min(c=>p.Distance(c.Position))/100;
                int back=allies.MinBy(c=>sign*c.Position.Y)!.Id;
                if(back==car.Id)Last+=dt;
                if(lastDefender!=null && lastDefender!=back && f.Time-lastRotation>1 &&
                   (lastDefender==car.Id || back==car.Id)) { Rotations++; lastRotation=f.Time; }
                lastDefender=back;
            }
            else lastDefender=null;
            bool empty=allies.All(c=>sign*c.Position.Y>-3200 || Math.Abs(c.Position.X)>1800);
            if(empty)Empty+=dt;
            if(sign*f.Ball.Y<0 && f.LastTouch==1-car.Team)
            {
                Threat+=dt;
                if(empty)UncoveredThreat+=dt;
            }
            if(car.Boost is double fuel)
            {
                FuelTime+=dt;
                if(fuel<10)Low+=dt;
                if(previous?.Boost is double old && old>fuel && old-fuel<40) Used+=old-fuel;
            }
            if(p.Z>300 && Math.Abs(p.X)<3880 && Math.Abs(p.Y)<4900)
            {
                if(!aerial){Aerials++;aerial=true;contact=false;}
                Air+=dt;
                if(!contact && p.Distance(f.Ball)<210){AerialContacts++;contact=true;}
            }
            else aerial=false;
            bool Closing(ReplayCar c) => c.Position.Distance(f.Ball)<900 &&
                frames[i-1].Cars.FirstOrDefault(o=>o.Id==c.Id) is {} prior &&
                prior.Position.Distance(f.Ball)-c.Position.Distance(f.Ball)>300*dt;
            if(Closing(car) && allies.Any(c=>c.Id!=car.Id && Closing(c))){
                if(f.Time-lastCommit>1.5)DoubleCommits.Add(f.Time);
                lastCommit=f.Time;
            }
            previous=car;
        }
    }
}

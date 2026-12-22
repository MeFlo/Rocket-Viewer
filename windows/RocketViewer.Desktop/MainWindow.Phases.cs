using System.Text.Json.Nodes;
using System.Windows.Controls;

namespace RocketViewer;

public partial class MainWindow
{
    private JsonObject[] _phaseGames = [];
    private int _phaseVersion;

    private void PhaseChanged(object sender,SelectionChangedEventArgs e)
    {
        if (ApiStats!=null) RenderPhases();
    }

    private void SetPhaseGames(JsonArray rows)
    {
        _phaseGames = _simulation ? [] : rows.OfType<JsonObject>().Where(LiveHistory.Eligible)
            .DistinctBy(m=>(GameCapture.Str(m,"id"),GameCapture.Str(m,"player"))).ToArray();
        RenderPhases();
    }

    private async void RenderPhases()
    {
        int version=++_phaseVersion;
        int days=PhasePeriod.SelectedIndex switch {1=>90,2=>30,3=>7,_=>0};
        var cutoff=days==0?DateTime.MinValue:DateTime.Today.AddDays(1-days);
        string? category=PhaseType.SelectedIndex switch {1=>"ranked",2=>"casual",3=>"turnier",_=>null};
        var selection=_phaseGames.Where(m=>(category==null || GameCapture.Str(m,"category")==category) &&
            DateTimeOffset.TryParse(GameCapture.Str(m,"at"),out var date) && date.LocalDateTime>=cutoff).ToArray();
        PhaseStatus.Text="Live-Ereignisse werden ausgewertet …";
        try
        {
            var result=await Task.Run(()=>(A:ApiStatistics.Read(selection,"spieler1"),
                B:ApiStatistics.Read(selection,"spieler2"),Model:new ChanceModel(selection)));
            if(version!=_phaseVersion)return;
            ApiStats.Update(_settings,result.A,result.B);
            PhaseStatus.Text=_simulation?"Diese Auswertung ist nur für echte API-Aufnahmen verfügbar.":
                $"{selection.Select(m=>m["id"]!.ToString()).Distinct().Count()} Spiele · nur Live-Aufnahmen · keine Replay-Daten";
            var model=result.Model;
            ChanceSummary.Text=$"{model.Count} zugeordnete Abschlüsse · Schätzungen aus der eigenen Spielhistorie, keine offiziellen Spielwerte.";
            string Describe(string slot)
            {
                string Line(string name, Estimate estimate) => estimate.Rated==0
                    ? $"{name}   –   ({estimate.Eligible} zugeordnet, zu wenig Vergleichsdaten)"
                    : $"{name}   {estimate.Expected:0.00} erwartet · {estimate.Actual} erzielt\n{estimate.Rated} von {estimate.Eligible} Situationen bewertet";
                return Line("Tore (xG)",model.For(slot,false))+"\n\n"+Line("Teamparaden",model.For(slot,true))+
                    "\n\nTrefferquote nach Distanz · unter 20 m / 20 bis unter 40 m / ab 40 m\n"+model.ZoneRates(slot);
            }
            ChanceName1.Text=_settings.NameFor("spieler1");
            ChanceName2.Text=_settings.NameFor("spieler2");
            ChanceFirst.Text=Describe("spieler1");
            ChanceSecond.Text=Describe("spieler2");
        }
        catch(Exception ex) when(ex is InvalidOperationException or FormatException or ArgumentException)
        {
            if(version==_phaseVersion) PhaseStatus.Text="Ereignisdaten unvollständig. Bitte neu laden.";
        }
    }
}

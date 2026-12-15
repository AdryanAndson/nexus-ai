using Nexus.Core.Automation;
using Nexus.Core.Learning;
using Nexus.Core.Security;

namespace Nexus.Tests;

public sealed class LearningTests : Fixture
{
    [Test]
    public void RoutineNeedsThreeIdenticalDemosAndStartsUnapproved()
    {
        Ready(Mode.Learner);
        Assert.Null(N.Teach("organizar planilha", Plan));
        Assert.Null(N.Teach("organizar planilha", Plan));
        var r = Assert.NotNull(N.Teach("organizar planilha", Plan));
        Assert.Equal(3, r.Support);
        Assert.False(r.Approved);
        Assert.Equal(3, r.Steps.Count);
    }

    [Test]
    public void ChangedPatternRevokesApproval()
    {
        Ready(Mode.Learner);
        for (int i = 0; i < 3; i++) N.Teach("t", Plan);
        N.ApproveRoutine("t");
        Assert.True(Assert.NotNull(N.Learner.Routines.Get("t")).Approved);
        var other = Plan.Append(new Step("excel", "click", "Fechar")).ToArray();
        for (int i = 0; i < 4; i++) N.Teach("t", other);
        var r = Assert.NotNull(N.Learner.Routines.Get("t"));
        Assert.False(r.Approved);
        Assert.Equal(4, r.Steps.Count);
    }

    [Test]
    public void ObserverModeDoesNotLearnAndUnauthorizedAppsAreRejected()
    {
        Ready(Mode.Observer);
        Assert.Throws<InvalidOperationException>(() => N.Teach("x", Plan));
        N.Guard.SetMode(Mode.Learner);
        Assert.Throws<UnauthorizedAccessException>(() => N.Teach("x", new[] { new Step("notepad", "click", "OK") }));
    }

    [Test]
    public void MinesRecurringPatternsAcrossTasks()
    {
        Ready(Mode.Learner);
        for (int i = 0; i < 2; i++) N.Teach("a", Plan);
        N.Teach("b", Plan.Append(new Step("excel", "click", "Imprimir")).ToArray());
        var p = N.Learner.Routines.MinePatterns();
        Assert.Equal(3, p[0].Support);
        Assert.Equal(3, p[0].Sequence.Count);
    }

    [Test]
    public void StepPredictionWithMeasuredAccuracy()
    {
        Ready(Mode.Assistant);
        Assert.Null(N.Learner.Metrics().StepPredictionAccuracy);
        for (int i = 0; i < 3; i++) N.Learner.Routines.RecordDemonstration("a", Plan);
        var sigs = Plan.Select(s => s.Signature).ToList();
        var p = Assert.NotNull(N.Learner.PredictNextStep(new[] { sigs[0] }));
        Assert.Equal(sigs[1], p.Next);
        Assert.Less(p.Confidence, 1.0, "confiança nunca é 100% com pouca evidência");
        Assert.True(N.Learner.ResolvePrediction(p.Id, sigs[1]));
        var p2 = Assert.NotNull(N.Learner.PredictNextStep(new[] { sigs[0], sigs[1] }));
        Assert.Equal(2, p2.Order);
        Assert.False(N.Learner.ResolvePrediction(p2.Id, "outra coisa"));
        Assert.Equal(0.5, Assert.HasValue(N.Learner.Metrics().StepPredictionAccuracy));
    }

    [Test]
    public void NoPredictionWithoutData() => Assert.Null(N.Learner.PredictNextStep(new[] { "x|y|z" }));

    [Test]
    public void CommandClassifierLearnsIncrementallyAndMeasuresItself()
    {
        Assert.Null(N.Learner.Metrics().CommandAccuracy);
        for (int i = 0; i < 2; i++)
        {
            N.Learner.TeachCommand("abrir planilha de vendas", "abrir_planilha");
            N.Learner.TeachCommand("abre a planilha do mês", "abrir_planilha");
            N.Learner.TeachCommand("organizar arquivos da pasta downloads", "organizar");
            N.Learner.TeachCommand("organize meus arquivos", "organizar");
        }
        var a = Assert.HasValue(N.Learner.ClassifyCommand("abra a planilha"));
        Assert.Equal("abrir_planilha", a.Action);
        Assert.Equal("organizar", Assert.HasValue(N.Learner.ClassifyCommand("organizar os arquivos")).Action);
        var m = N.Learner.Metrics();
        Assert.True(m.CommandAccuracy > 0.5, "acerto prequencial medido: " + m.CommandAccuracy);
        Assert.True(N.Learner.Commands.Unlearn("organizar"));
        Assert.Equal("abrir_planilha", Assert.HasValue(N.Learner.ClassifyCommand("organizar os arquivos")).Action);
    }

    [Test]
    public void HabitsAreDetectedAcrossDaysAndPredictionsImprove()
    {
        N.Guard.AllowApp("outlook", true, false);
        N.Guard.AllowApp("excel", true, false);
        N.Guard.AllowApp("chrome", true, false);
        N.Guard.StartObservation();
        var monday = new DateTime(2026, 3, 2);
        for (int day = 0; day < 5; day++)
        {
            Clock.Local = monday.AddDays(day).AddHours(8).AddMinutes(5);
            N.RecordActivity("outlook");
            Clock.Advance(TimeSpan.FromMinutes(30));
            N.RecordActivity("excel");
            Clock.Advance(TimeSpan.FromHours(4));
            N.RecordActivity("chrome");
        }
        var habits = N.Learner.Habits.Habits();
        Assert.True(habits.Any(h => h.App == "outlook" && h.Hour == 8 && !h.Weekend && h.DaysObserved == 5), "hábito das 8h");
        var m = N.Learner.Metrics();
        Assert.True(m.HabitPredictions >= 10, "previsões medidas: " + m.HabitPredictions);
        Assert.True(m.HabitPredictionAccuracy >= 0.6, "acerto medido: " + m.HabitPredictionAccuracy);
        Clock.Local = monday.AddDays(7).AddHours(8).AddMinutes(40);
        N.RecordActivity("outlook");
        var next = Assert.NotNull(N.Learner.Habits.PredictNow());
        Assert.Equal("excel", next.App);
    }

    [Test]
    public void ActivityIsNotRecordedWithoutObservationOrPermission()
    {
        N.Guard.AllowApp("excel", true, false);
        Assert.Null(N.RecordActivity("excel"));
        N.Guard.StartObservation();
        Assert.Null(N.RecordActivity("notepad"));
        N.RecordActivity("excel");
        Assert.Equal(1L, N.Learner.Habits.Count);
    }

    [Test]
    public void LearnsFromFailuresAndRevokesAfterTwoInARow()
    {
        var failing = new RecordingExecutor { OnExecute = s => { if (s.Target == "Salvar") throw new InvalidOperationException("botão não encontrado"); } };
        N.Dispose();
        N = Make(ui: failing);
        Ready(Mode.Supervised, automate: true);
        N.Guard.SetMode(Mode.Learner);
        for (int i = 0; i < 3; i++) N.Teach("r", Plan);
        N.ApproveRoutine("r");
        N.Guard.SetMode(Mode.Supervised);
        var r1 = N.RunRoutine("r");
        Assert.False(r1.Ok);
        Assert.Equal(2, r1.Executed);
        Assert.True(Assert.NotNull(N.Learner.Routines.Get("r")).Approved, "uma falha ainda mantém a aprovação");
        var r2 = N.RunRoutine("r");
        Assert.Contains("revogada", r2.Reason);
        var routine = Assert.NotNull(N.Learner.Routines.Get("r"));
        Assert.False(routine.Approved);
        Assert.Equal(2, routine.Failures);
        Assert.Equal(0.0, routine.Reliability);
        Assert.True(N.Memory.Search("rotina falhou botão").Count > 0, "o erro vira memória episódica");
    }
}

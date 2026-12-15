using System.Diagnostics;
using System.Net;
using System.Text;
using Nexus.Core;
using Nexus.Core.Automation;
using Nexus.Core.Llm;
using Nexus.Core.Memory;
using Nexus.Core.Persona;
using Nexus.Core.Resources;
using Nexus.Core.Security;
using Nexus.Core.Vision;

namespace Nexus.Tests;

public sealed class FileAutomationTests : Fixture
{
    [Test]
    public void OrganizesOnlyInsideAllowedFoldersWithoutOverwriting()
    {
        var dir = NewTempDir();
        File.WriteAllText(Path.Combine(dir, "nota.txt"), "a");
        File.WriteAllText(Path.Combine(dir, "foto.JPG"), "b");
        File.WriteAllText(Path.Combine(dir, "dados.csv"), "c");
        Directory.CreateDirectory(Path.Combine(dir, "Documentos"));
        File.WriteAllText(Path.Combine(dir, "Documentos", "nota.txt"), "já existia");
        Assert.Throws<UnauthorizedAccessException>(() => N.Files.PlanOrganize(dir));
        N.Guard.AllowFolder(dir);
        Assert.Equal(3, N.Files.PlanOrganize(dir).Count);
        Assert.Equal(3, N.Files.Organize(dir));
        Assert.True(File.Exists(Path.Combine(dir, "Imagens", "foto.JPG")));
        Assert.True(File.Exists(Path.Combine(dir, "Planilhas", "dados.csv")));
        Assert.Equal("já existia", File.ReadAllText(Path.Combine(dir, "Documentos", "nota.txt")));
        Assert.True(File.Exists(Path.Combine(dir, "Documentos", "nota (2).txt")));
    }

    [Test]
    public void PathTraversalIsBlocked()
    {
        var dir = NewTempDir();
        N.Guard.AllowFolder(dir);
        Assert.False(N.Guard.IsPathAllowed(Path.Combine(dir, "..", "fora.txt")));
        Assert.False(N.Guard.IsPathAllowed(dir + "_irmao" + Path.DirectorySeparatorChar + "x.txt"));
        Assert.Throws<UnauthorizedAccessException>(() => N.Files.CreateDocument(Path.Combine(dir, "..", "fora.txt"), "x"));
        Assert.True(N.Guard.IsPathAllowed(Path.Combine(dir, "sub", "ok.txt")));
    }

    [Test]
    public void CreatesDocumentsAndSortsCsvNumerically()
    {
        var dir = NewTempDir();
        N.Guard.AllowFolder(dir);
        var doc = N.Files.CreateDocument(Path.Combine(dir, "lista.md"), "# Compras\n- pão");
        Assert.Contains("pão", File.ReadAllText(doc));
        var csv = Path.Combine(dir, "vendas.csv");
        File.WriteAllLines(csv, new[] { "produto;valor", "b;10,5", "a;2", "c;100" });
        var outPath = N.Files.SortCsv(csv, "valor", descending: true);
        var lines = File.ReadAllLines(outPath);
        Assert.Equal("c;100", lines[1]);
        Assert.Equal("a;2", lines[3]);
        Assert.Equal("produto;valor", File.ReadAllLines(csv)[0], "original preservado");
    }

    [Test]
    public void FileRoutineRunsInSupervisedModeWithConfirmation()
    {
        var dir = NewTempDir();
        File.WriteAllText(Path.Combine(dir, "a.pdf"), "x");
        N.Guard.AllowFolder(dir);
        N.Guard.SetMode(Mode.Learner);
        var steps = new[] { new Step("arquivos", "organize_folder", dir) };
        for (int i = 0; i < 3; i++) N.Teach("organizar downloads", steps);
        N.ApproveRoutine("organizar downloads");
        N.Guard.SetMode(Mode.Supervised);
        Assert.False(N.RunRoutine("organizar downloads").Ok, "mover arquivos pede confirmação");
        N.ConfirmSensitive = _ => true;
        Assert.True(N.RunRoutine("organizar downloads").Ok);
        Assert.True(File.Exists(Path.Combine(dir, "PDFs", "a.pdf")));
    }
}

public sealed class BrainTests : Fixture
{
    string Say(string s) => N.Brain.RespondAsync(s).Result.Text;

    [Test]
    public void RemembersAndRecallsInPortuguese()
    {
        Assert.Contains("Guardado", Say("Lembre que meu aniversário é em 14 de agosto"));
        Assert.Contains("14 de agosto", Say("o que você sabe sobre meu aniversário?"));
        Assert.Contains("aniversário", N.Memory.List(MemoryKind.LongTerm)[0].Content);
    }

    [Test]
    public void LearnsConceptsCorrectionsAndCommands()
    {
        Say("aprenda: SLA é o prazo máximo de atendimento combinado com o cliente");
        Assert.Contains("prazo máximo", Say("pesquise SLA"));
        Assert.Contains("Corrigido", Say("corrija: SLA => SLA é o acordo de nível de serviço"));
        Assert.Contains("nível de serviço", Say("o que você sabe sobre SLA"));
        Say("ensine: verificar impressora => checar_impressora");
        Say("ensine: a impressora parou => checar_impressora");
        Assert.Contains("checar_impressora", Say("a impressora travou"));
    }

    [Test]
    public void ForgetAsksConfirmationFirst()
    {
        Say("lembre: a senha do roteador fica na gaveta");
        var r = N.Brain.RespondAsync("esqueça roteador").Result;
        var pending = Assert.NotNull(r.Pending);
        Assert.Equal(1, N.Memory.Count());
        Assert.Contains("1 memória", pending.Execute(CancellationToken.None).Result);
        Assert.Equal(0, N.Memory.Count());
    }

    [Test]
    public void HonestAboutBeingAProgramAndAboutUnknowns()
    {
        Assert.Contains("programa", Say("você tem sentimentos?"));
        Assert.Contains("Não sei", Say("qual a raiz quadrada de banana?"));
        Assert.Contains("Ainda sem medições", Say("status"));
    }

    [Test]
    public void PersonalityPersistsAndShapesReplies()
    {
        var dir = NewTempDir();
        using (var a = Make(dir: dir))
            a.SavePersona(new Personality { AiName = "Jarvis", Treatment = "chefe", Formality = 9, Goals = "estudar inglês" });
        using var b = Make(dir: dir);
        Assert.Equal("Jarvis", b.Persona.AiName);
        string hello = b.Brain.RespondAsync("bom dia").Result.Text;
        Assert.Contains("chefe", hello);
        Assert.Contains("estudar inglês", b.Brain.RespondAsync("o que devo fazer?").Result.Text);
        Assert.Contains("não afirme ter consciência", b.Persona.SystemPrompt(""));
    }

    [Test]
    public void RoutineByChatNeedsApprovalAndConfirmation()
    {
        var ui = new RecordingExecutor();
        N.Dispose();
        N = Make(ui: ui);
        Ready(Mode.Learner, automate: true);
        for (int i = 0; i < 3; i++) N.Teach("relatorio semanal", Plan);
        Assert.Contains("não foi aprovada", Say("execute a rotina relatorio semanal"));
        N.ApproveRoutine("relatorio semanal");
        N.Guard.SetMode(Mode.Supervised);
        var r = N.Brain.RespondAsync("execute a rotina relatório semanal").Result;
        Assert.Equal(0, ui.Executed.Count);
        Assert.Contains("concluída", Assert.NotNull(r.Pending).Execute(CancellationToken.None).Result);
        Assert.Equal(3, ui.Executed.Count);
    }
}

public sealed class LlmTests : Fixture
{
    sealed class FakeServer : HttpMessageHandler
    {
        public string? LastBody;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/health")) return new HttpResponseMessage(HttpStatusCode.OK);
            if (req.Content != null)
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await req.Content.ReadAsStringAsync(ct));
                LastBody = string.Join("\n", doc.RootElement.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("content").GetString()));
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\" Resposta do modelo local. \"}}]}", Encoding.UTF8, "application/json"),
            };
        }
    }

    [Test]
    public void WorksWithoutModel()
    {
        Assert.False(N.LlmConfigured);
        Assert.Contains("nenhum", N.Stats().Model);
        Assert.False(N.Brain.RespondAsync("me conte uma história").Result.UsedLanguageModel);
    }

    [Test]
    public void UsesLocalModelWithMemoriesAsContext()
    {
        var fake = new FakeServer();
        N.ConfigureLlm(new LlmSettings { Enabled = true, ServerPath = "", ModelPath = "" }, fake);
        N.Memory.Add(MemoryKind.LongTerm, "O usuário trabalha com suporte técnico numa clínica");
        var r = N.Brain.RespondAsync("me dê dicas para meu trabalho de suporte técnico").Result;
        Assert.True(r.UsedLanguageModel);
        Assert.Equal("Resposta do modelo local.", r.Text);
        Assert.Contains("suporte técnico numa clínica", fake.LastBody);
        Assert.Contains("não afirme ter consciência", fake.LastBody);
    }

    [Test]
    public void RefusesToLoadModelWithoutEnoughRam()
    {
        var dir = NewTempDir();
        var model = Path.Combine(dir, "m.gguf");
        File.WriteAllBytes(model, new byte[1024 * 1024]);
        var server = Path.Combine(dir, "llama-server");
        File.WriteAllText(server, "");
        var m = new LlamaServerModel(new LlmSettings { ServerPath = server, ModelPath = model }, () => 100L * 1024 * 1024);
        var (fits, why) = m.CheckResources();
        Assert.False(fits);
        Assert.Contains("RAM livre insuficiente", why);
        m.Dispose();
    }
}

public sealed class VisionTests : Fixture
{
    static Frame Solid(int w, int h, byte v)
    {
        var b = new byte[w * h * 4];
        for (int i = 0; i < b.Length; i += 4) { b[i] = v; b[i + 1] = v; b[i + 2] = v; b[i + 3] = 255; }
        return new Frame(b, w, h);
    }

    [Test]
    public void DetectsVisualChanges()
    {
        var a = FrameSignature.Of(Solid(640, 480, 20));
        var b = FrameSignature.Of(Solid(640, 480, 20));
        var half = Solid(640, 480, 20);
        for (int y = 0; y < 240; y++) for (int x = 0; x < 640; x++) { int p = (y * 640 + x) * 4; half.Bgra[p] = half.Bgra[p + 1] = half.Bgra[p + 2] = 220; }
        var c = FrameSignature.Of(half);
        Assert.Equal(0.0, a.Difference(b));
        Assert.True(a.Difference(c) > 0.3, "mudança detectada: " + a.Difference(c));
    }

    [Test]
    public void SchedulerSlowsDownWhenIdleAndUnderLoad()
    {
        var s = new AdaptiveScheduler { Min = TimeSpan.FromSeconds(1), Max = TimeSpan.FromSeconds(10) };
        Assert.Equal(TimeSpan.FromSeconds(1), s.Next(true));
        TimeSpan t = TimeSpan.Zero;
        for (int i = 0; i < 20; i++) t = s.Next(false);
        Assert.Equal(TimeSpan.FromSeconds(10), t);
        Assert.Equal(TimeSpan.FromSeconds(3), s.Next(true, 3.0));
    }

    [Test]
    public void RecognizesKnownScreensAndRecurringActivity()
    {
        N.Guard.AllowApp("excel", true, false);
        N.Guard.StartObservation();
        var elems = new[] { new UiElementInfo("Button", "Salvar", "b1"), new UiElementInfo("Edit", "Nome", "e1") };
        var first = Assert.NotNull(N.ProcessObservation(new Observation("excel", "Vendas - Excel", "Total 100", elems, null)));
        Assert.True(first.Screen!.IsNew);
        var again = Assert.NotNull(N.ProcessObservation(new Observation("excel", "Vendas - Excel", "Total 250", elems, null)));
        Assert.False(again.Screen!.IsNew);
        Assert.Equal(2, again.Screen.TimesSeen);
        Assert.Equal(1L, N.Screens.Count);
        Assert.True(N.Memory.Search("Salvar Excel Vendas").Count > 0);
    }

    [Test]
    public void GovernorThrottlesAboveCpuLimitAndInEcoMode()
    {
        var s = N.Resources.Settings;
        s.CpuLimitPercent = 10;
        s.EcoMode = false;
        N.Resources.Save(s);
        Assert.Equal(1.0, N.Resources.LoadMultiplier(5));
        Assert.Equal(3.0, N.Resources.LoadMultiplier(30));
        s.EcoMode = true;
        N.Resources.Save(s);
        Assert.Equal(2.0, N.Resources.LoadMultiplier(5));
    }

    [Test]
    public void StorageLimitStopsStoringScreenText()
    {
        var s = N.Resources.Settings;
        s.StorageLimitMb = 0;
        N.Resources.Save(s);
        N.Guard.AllowApp("excel", true, false);
        N.Guard.StartObservation();
        var r = Assert.NotNull(N.ProcessObservation(new Observation("excel", "Tela", "texto", Array.Empty<UiElementInfo>(), null)));
        Assert.False(r.Stored);
        Assert.Contains("limite de armazenamento", r.Note);
    }
}

public sealed class PerformanceTests : Fixture
{
    static double RamMb() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); using var p = Process.GetCurrentProcess(); p.Refresh(); return p.WorkingSet64 / 1048576.0; }

    [Test]
    public void IdleEngineUsesLessThan300Mb()
    {
        var st = N.Stats();
        Assert.Less(RamMb(), 300, "RAM em repouso");
        Assert.True(st.AuditOk);
    }

    [Test]
    public void FiveThousandMemoriesSearchFastAndStaysLight()
    {
        var words = "casa carro estudo planilha arquivo reunião código projeto café música jogo livro rota clínica impressora rede".Split(' ');
        var rnd = new Random(7);
        N.Db.Transaction(() =>
        {
            for (int i = 0; i < 5000; i++)
                N.Memory.Add(MemoryKind.LongTerm, string.Join(' ', Enumerable.Range(0, 8).Select(_ => words[rnd.Next(words.Length)])) + " item" + i);
        });
        N.Memory.Search("aquecimento");
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 10; i++) N.Memory.Search("planilha de estudo da clínica");
        double ms = sw.Elapsed.TotalMilliseconds / 10;
        Console.WriteLine($"        busca em 5000 memórias: {ms:0} ms; RAM: {RamMb():0} MB");
        Assert.Less(ms, 500, "tempo de busca (ms)");
        Assert.Less(RamMb(), 300, "RAM com 5000 memórias");
    }

    [Test]
    public void SimulatedObservationStaysUnder1Gb()
    {
        N.Guard.AllowApp("excel", true, false);
        N.Guard.AllowApp("chrome", true, false);
        N.Guard.StartObservation();
        var frame = new Frame(new byte[1920 * 1080 * 4], 1920, 1080);
        for (int i = 0; i < 300; i++)
        {
            frame.Bgra[(i * 4097) % frame.Bgra.Length] = (byte)i;
            var sig = FrameSignature.Of(frame);
            string app = i % 2 == 0 ? "excel" : "chrome";
            N.ProcessObservation(new Observation(app, $"Janela {i % 25}", "texto lido pelo OCR " + i,
                new[] { new UiElementInfo("Button", "Botão " + (i % 25), "") }, sig));
        }
        Console.WriteLine($"        RAM após 300 observações 1080p: {RamMb():0} MB");
        Assert.Less(RamMb(), 1024, "RAM durante observação");
        Assert.Equal(50L, N.Screens.Count);
    }
}

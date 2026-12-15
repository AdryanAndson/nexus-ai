using Nexus.Core;
using Nexus.Core.Data;
using Nexus.Core.Memory;
using Nexus.Core.Text;

namespace Nexus.Tests;

public sealed class DatabaseTests : Fixture
{
    [Test]
    public void SqliteRoundTripsUnicodeNumbersBlobsAndNulls()
    {
        N.Db.Exec("CREATE TABLE t(a TEXT, b INTEGER, c REAL, d BLOB, e TEXT)");
        N.Db.Exec("INSERT INTO t VALUES(?1,?2,?3,?4,?5)", "Ação ção 日本 😀", 42L, 3.5, new byte[] { 1, 2, 3 }, null);
        var r = Assert.NotNull(N.Db.One("SELECT * FROM t"));
        Assert.Equal("Ação ção 日本 😀", r.Str("a"));
        Assert.Equal(42L, r.Long("b"));
        Assert.Equal(3.5, r.Dbl("c"));
        Assert.Equal(3, r.Blob("d").Length);
        Assert.Null(r["e"]);
    }

    [Test]
    public void TransactionRollsBackOnError()
    {
        N.Db.Exec("CREATE TABLE t(a INTEGER)");
        Assert.Throws<InvalidOperationException>(() => N.Db.Transaction(() =>
        {
            N.Db.Exec("INSERT INTO t VALUES(1)");
            throw new InvalidOperationException("x");
        }));
        Assert.Equal(0L, N.Db.Scalar("SELECT COUNT(*) FROM t"));
    }

    [Test]
    public void SqlErrorsBecomeExceptions() => Assert.Throws<SqliteException>(() => N.Db.Exec("SELEC nada"));

    [Test]
    public void SettingsAndCountersPersistAcrossRestarts()
    {
        var dir = NewTempDir();
        using (var a = Make(dir: dir)) { a.Db.SetSetting("x", new[] { 1, 2 }); a.Db.Bump("c", 5); }
        using var b = Make(dir: dir);
        Assert.Equal(2, b.Db.GetSetting("x", Array.Empty<int>()).Length);
        Assert.Equal(5L, b.Db.Counter("c"));
    }
}

public sealed class MemoryTests : Fixture
{
    [Test]
    public void AddSearchUpdateDelete()
    {
        long a = N.Memory.Add(MemoryKind.LongTerm, "Prefiro café sem açúcar pela manhã");
        N.Memory.Add(MemoryKind.Semantic, "Python é uma linguagem de programação");
        N.Memory.Add(MemoryKind.LongTerm, "Minha cor favorita é azul");
        var hit = N.Memory.Search("cafe sem acucar")[0];
        Assert.Equal(a, hit.Id);
        Assert.True(N.Memory.Update(a, "Prefiro chá verde"));
        Assert.Equal("Prefiro chá verde", Assert.NotNull(N.Memory.Get(a)).Content);
        Assert.Equal(a, N.Memory.Search("cha verde")[0].Id);
        Assert.True(N.Memory.Delete(a));
        Assert.Null(N.Memory.Get(a));
    }

    [Test]
    public void SearchToleratesPluralAndTypos()
    {
        long id = N.Memory.Add(MemoryKind.LongTerm, "Reunião de planejamento toda segunda-feira");
        N.Memory.Add(MemoryKind.LongTerm, "Comprar ração do gato");
        Assert.Equal(id, N.Memory.Search("reunioes planejamentos")[0].Id);
    }

    [Test]
    public void ValidationAndRedaction()
    {
        Assert.Throws<ArgumentException>(() => N.Memory.Add(MemoryKind.LongTerm, "   "));
        Assert.Throws<ArgumentException>(() => N.Memory.Forget());
        long id = N.Memory.Add(MemoryKind.LongTerm, "minha senha: hunter2 e CPF 123.456.789-09");
        var c = Assert.NotNull(N.Memory.Get(id)).Content;
        Assert.DoesNotContain("hunter2", c);
        Assert.DoesNotContain("123.456", c);
    }

    [Test]
    public void ShortTermExpiresPromotesAndConsolidates()
    {
        long temp = N.Memory.Add(MemoryKind.ShortTerm, "objetivo temporário de hoje", ttlSeconds: 10);
        long used = N.Memory.Add(MemoryKind.ShortTerm, "projeto NEXUS usa SQLite", ttlSeconds: 3600);
        N.Memory.Add(MemoryKind.LongTerm, "fato repetido sobre rotina de estudo");
        N.Memory.Add(MemoryKind.LongTerm, "fato repetido sobre rotina de estudo");
        for (int i = 0; i < 3; i++) N.Memory.Search("projeto NEXUS SQLite");
        Assert.Equal(2, N.Memory.Count(MemoryKind.ShortTerm));
        Clock.Advance(TimeSpan.FromSeconds(20));
        var rep = N.Memory.Consolidate();
        Assert.Equal(1, rep.Promoted);
        Assert.Equal(1, rep.Expired);
        Assert.Equal(1, rep.Merged);
        Assert.Null(N.Memory.Get(temp));
        Assert.Equal(MemoryKind.LongTerm, Assert.NotNull(N.Memory.Get(used)).Kind);
    }

    [Test]
    public void CorrectionUpdatesKnowledgeAndLeavesEpisode()
    {
        N.Memory.Add(MemoryKind.Semantic, "A capital da Austrália é Sydney");
        var fixedItem = Assert.NotNull(N.Memory.Correct("capital da Australia", "A capital da Austrália é Camberra"));
        Assert.Contains("Camberra", fixedItem.Content);
        Assert.Equal(1, N.Memory.Count(MemoryKind.Episodic));
        Assert.Equal(1L, N.Learner.Metrics().Corrections);
    }

    [Test]
    public void ForgetByQueryTagAndKindAndExport()
    {
        N.Memory.Add(MemoryKind.LongTerm, "senha do wifi antiga", new[] { "rede" });
        N.Memory.Add(MemoryKind.LongTerm, "gosto de ficção científica", new[] { "gostos" });
        N.Memory.Add(MemoryKind.Episodic, "abri o Excel");
        Assert.Equal(1, N.Forget(tag: "rede"));
        Assert.Equal(1, N.Forget(kind: MemoryKind.Episodic));
        string f = Path.Combine(NewTempDir(), "m.json");
        Assert.Equal(1, N.Memory.Export(f));
        Assert.Contains("ficção científica", File.ReadAllText(f));
    }

    [Test]
    public void EncryptedAtRestButReadable()
    {
        var dir = NewTempDir();
        var key = AesGcmCipher.NewKey();
        using (var enc = Make(new AesGcmCipher(key), dir))
        {
            long id = enc.Memory.Add(MemoryKind.LongTerm, "Meu médico favorito é o Dr. Silva");
            Assert.Contains("Dr. Silva", Assert.NotNull(enc.Memory.Get(id)).Content);
            var raw = enc.Db.One("SELECT content FROM memories WHERE id=?1", id)!.Str("content");
            Assert.True(raw.StartsWith("enc1:"), "conteúdo deveria estar cifrado");
            Assert.DoesNotContain("Silva", raw);
            Assert.Equal(id, enc.Memory.Search("medico favorito")[0].Id);
        }
        using var wrong = Make(new AesGcmCipher(AesGcmCipher.NewKey()), dir);
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => wrong.Memory.List());
    }

    [Test]
    public void EmbeddingSimilarityIsMeaningful()
    {
        Assert.True(Embedding.Similarity("organizar planilha de vendas", "organizar planilhas") >
                    Embedding.Similarity("organizar planilha de vendas", "receita de bolo"));
        var v = Embedding.Of("teste de vetor");
        Assert.Equal(v.Count, SparseVector.FromBytes(v.ToBytes()).Count);
        Assert.True(Math.Abs(v.Dot(v) - 1) < 1e-4, "vetor normalizado");
    }

    [Test]
    public void ForgetEverythingErasesLearningButKeepsAudit()
    {
        N.Guard.AllowApp("excel", true, false);
        N.Guard.SetMode(Nexus.Core.Security.Mode.Learner);
        N.Guard.StartObservation();
        N.Memory.Add(MemoryKind.LongTerm, "algo pessoal");
        N.RecordActivity("excel");
        N.Learner.TeachCommand("abrir planilha", "abrir");
        for (int i = 0; i < 3; i++) N.Teach("t", new[] { new Nexus.Core.Automation.Step("excel", "click", "OK") });
        N.ForgetEverything();
        Assert.Equal(0, N.Memory.Count());
        Assert.Equal(0L, N.Learner.Habits.Count);
        Assert.Equal(0, N.Learner.Routines.All().Count);
        Assert.Null(N.Learner.ClassifyCommand("abrir planilha"));
        Assert.True(N.AuditOk(force: true));
        Assert.Contains("ESQUECER_TUDO", N.Audit.Recent(1)[0].Action);
    }
}

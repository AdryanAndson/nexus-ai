namespace Nexus.Core;

/// <summary>Relógio injetável (os testes controlam o tempo). Unidade: segundos Unix, horário local para hábitos.</summary>
public interface IClock
{
    double Now { get; }
    DateTime LocalNow { get; }
}

public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();
    public double Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    public DateTime LocalNow => DateTime.Now;
}

public sealed class ManualClock : IClock
{
    public DateTime Local { get; set; }
    public ManualClock(DateTime start) { Local = start; }
    public double Now => new DateTimeOffset(DateTime.SpecifyKind(Local, DateTimeKind.Utc)).ToUnixTimeMilliseconds() / 1000.0;
    public DateTime LocalNow => Local;
    public void Advance(TimeSpan t) => Local += t;
}

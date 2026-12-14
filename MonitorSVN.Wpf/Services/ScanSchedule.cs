namespace MonitorSVN.Services;

/// <summary>
/// Agenda das varreduras: a cada N minutos, alinhada ao relogio a partir da meia-noite (60 = hora cheia, como
/// sempre foi; 15 = :00, :15, :30, :45).
/// </summary>
public static class ScanSchedule
{
    public const int DefaultMinutes = 60;

    private static int Slot(DateTime t, int minutes) => (int)(t.TimeOfDay.TotalMinutes / minutes);

    /// <summary>true se ja entrou numa faixa de horario depois da faixa da ultima varredura.</summary>
    public static bool IsDue(DateTime now, DateTime? lastRun, int minutes)
    {
        if (minutes < 1) minutes = DefaultMinutes;
        if (lastRun is not { } last) return true;
        if (now <= last) return false;
        if (now.Date > last.Date) return true;
        return Slot(now, minutes) > Slot(last, minutes);
    }

    /// <summary>Inicio da proxima faixa depois da ultima varredura (ou a meia-noite seguinte, se a faixa nao couber no dia).</summary>
    public static DateTime Next(DateTime lastRun, int minutes)
    {
        if (minutes < 1) minutes = DefaultMinutes;
        var start = lastRun.Date.AddMinutes((Slot(lastRun, minutes) + 1) * minutes);
        return start.Date > lastRun.Date ? lastRun.Date.AddDays(1) : start;
    }
}

/// <summary>
/// Vigia do proprio monitor: avisa quando, em horario comercial, nenhuma varredura completa termina ha tempo demais
/// (SVN inacessivel, rede caida, maquina travada). Uma varredura so conta se leu todos os diretorios.
/// </summary>
public static class ScanWatchdog
{
    public static readonly TimeSpan MinThreshold = TimeSpan.FromHours(2);

    /// <summary>Tempo sem varredura completa a partir do qual avisa: 2 h, ou 2 intervalos se for maior.</summary>
    public static TimeSpan Threshold(int intervalMinutes)
    {
        var two = TimeSpan.FromMinutes(2.0 * Math.Max(1, intervalMinutes));
        return two > MinThreshold ? two : MinThreshold;
    }

    /// <summary>Segunda a sexta, das 7h as 19h.</summary>
    public static bool InBusinessHours(DateTime now) =>
        now.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && now.Hour is >= 7 and < 19;

    /// <summary>
    /// Ponto de partida da contagem: a ultima varredura completa ou, se for anterior, a abertura do app (nao avisa logo
    /// que o app abre na segunda de manha com a ultima varredura de sexta).
    /// </summary>
    public static DateTime Reference(DateTime? lastFullScan, DateTime startedAt) =>
        lastFullScan is { } l && l > startedAt ? l : startedAt;

    public static bool IsStale(DateTime now, DateTime? lastFullScan, DateTime startedAt, int intervalMinutes) =>
        InBusinessHours(now) && now - Reference(lastFullScan, startedAt) >= Threshold(intervalMinutes);

    public static string Message(DateTime now, DateTime reference) =>
        $"Monitor SVN: sem varredura completa há {SummaryCalculator.Format(TimeSpan.FromMinutes((int)(now - reference).TotalMinutes))} " +
        $"(a última terminou às {reference:HH:mm} de {reference:dd/MM}). Confira o acesso ao SVN e ao Jenkins na máquina {Environment.MachineName}.";
}

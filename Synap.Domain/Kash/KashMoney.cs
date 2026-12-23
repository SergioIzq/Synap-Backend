namespace Synap.Domain;

/// <summary>Una cuenta que con lo programado quedará en negativo, y el primer día en que ocurre.</summary>
public sealed record KashAccountAtRisk(string Name, DateOnly FirstNegativeOn, decimal LowestBalance);

/// <summary>Un cargo programado de hoy que aún no ha pasado, o de mañana.</summary>
public sealed record KashCharge(string Concept, decimal Amount, bool IsToday);

public sealed record KashExceededBudget(string Category, decimal Spent, decimal Limit);

public sealed record KashPriceIncrease(string Concept, decimal PreviousAmount, decimal NewAmount);

/// <summary>Lo que el dinero necesita hoy del usuario, con los importes que da Kash.</summary>
public sealed record KashNotices(
    IReadOnlyList<KashAccountAtRisk> Accounts,
    IReadOnlyList<KashCharge> Charges,
    IReadOnlyList<KashExceededBudget> Budgets,
    IReadOnlyList<KashPriceIncrease> PriceIncreases)
{
    public bool IsEmpty => Accounts.Count + Charges.Count + Budgets.Count + PriceIncreases.Count == 0;

    /// <summary>
    /// Si justifica un briefing por sí solo. Un presupuesto superado lo sigue estando hasta fin de
    /// mes: acompaña, pero no basta (conexion-y-avisos-kash design.md D5).
    /// </summary>
    public bool IsWorthABriefing => Accounts.Count + Charges.Count > 0;
}

/// <summary>El resultado de preguntar a Kash por un usuario. Un fallo nunca lleva datos supuestos.</summary>
public abstract record KashMoney
{
    private KashMoney()
    {
    }

    public sealed record NotConnected : KashMoney;

    public sealed record NeedsReconnect : KashMoney;

    public sealed record Unavailable : KashMoney;

    public sealed record Ok(KashNotices Notices) : KashMoney;
}

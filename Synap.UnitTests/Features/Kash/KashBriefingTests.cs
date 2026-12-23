using Synap.Application.Features.Briefing;
using Synap.Application.Features.Kash;
using Synap.Domain;
using Synap.UnitTests.Features.Briefing;
using Synap.UnitTests.Features.Settings;

namespace Synap.UnitTests.Features.Kash;

/// <summary>conexion-y-avisos-kash 1.6: la sección de dinero del briefing (specs/briefing).</summary>
public class KashBriefingTests
{
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 23, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Leisure = Guid.NewGuid();

    private readonly KashWorld _kash = new();

    private Task<BriefingContent> BuildAsync(IBriefingReadRepository? rest = null)
        => new BriefingContentService(
            rest ?? new BriefingDeliveryServiceTests.FakeBriefingReadRepository(), new FakeCalendarReader(), new FakeCalendarSynchronizer(), new FakeAiServiceClient(),
            kash: _kash.Reader(), kashTimeout: TimeSpan.FromMilliseconds(50))
            .BuildAsync(Me, Now, "Europe/Madrid");

    private void ExceedABudget() => _kash.Says(budgets: [new(Leisure, 100m, "Ocio")], spent: [new(Leisure, 1234.5m)]);

    [Fact]
    public async Task With_the_setting_on_it_lists_every_notice_in_order_with_amounts()
    {
        _kash.Connect(Me, inBriefing: true);
        _kash.Says(
            charges: [new(new DateTime(2026, 12, 24), 340m, "Seguro")],
            accounts: [new(-40.5m, new DateTime(2026, 12, 28), "Nómina")],
            budgets: [new(Leisure, 100m, "Ocio")], spent: [new(Leisure, 1234.5m)],
            increases: [new(12.99m, 14.99m, "Netflix")]);

        var text = BriefingMessage.Text(await BuildAsync(), "Europe/Madrid")!;

        Assert.EndsWith(
            "💶 <b>Dinero</b>"
            + "\n· ⚠️ Nómina quedará en negativo el 28 de diciembre (hasta -40,50 €)"
            + "\n· Mañana se cobra Seguro: 340,00 €"
            + "\n· Presupuesto superado en Ocio: 1.234,50 € de 100,00 €"
            + "\n· Ha subido Netflix: de 12,99 € a 14,99 €",
            text);
    }

    [Fact]
    public async Task By_default_kash_is_not_even_read()
    {
        _kash.Connect(Me);
        _kash.Says(charges: [new(new DateTime(2026, 12, 24), 340m, "Seguro")]);

        Assert.True((await BuildAsync()).IsEmpty);
        Assert.Empty(_kash.Client.Calls);
    }

    /// <summary>specs/briefing «Kash no responde»: el resto se envía, con una línea que lo dice.</summary>
    [Fact]
    public async Task A_slow_kash_does_not_hold_the_rest_back()
    {
        _kash.Connect(Me, inBriefing: true);
        _kash.Client.HangsForever = true;
        var rest = new BriefingDeliveryServiceTests.FakeBriefingReadRepository
        {
            UntaggedFor = _ => new BriefingSection<BriefingNote>([new BriefingNote(Guid.NewGuid(), "Una nota", "algo")], 1),
        };

        var text = BriefingMessage.Text(await BuildAsync(rest), null)!;

        Assert.Contains("Una nota", text);
        Assert.Contains("No se ha podido consultar Kash.", text);
        Assert.False(_kash.Connections.Marked(Me));
    }

    /// <summary>specs/briefing «Solo un presupuesto superado»: no se envía, pero quien lo pide lo ve.</summary>
    [Fact]
    public async Task An_exceeded_budget_alone_is_not_worth_a_message_but_is_told_when_asked()
    {
        _kash.Connect(Me, inBriefing: true);
        ExceedABudget();

        var content = await BuildAsync();

        Assert.Null(BriefingMessage.Text(content, null));
        Assert.StartsWith(BriefingMessage.NothingToReport, BriefingMessage.EmptyAnswer(content));
        Assert.Contains("Presupuesto superado en Ocio", BriefingMessage.EmptyAnswer(content));
    }

    [Fact]
    public async Task Neither_an_outage_nor_a_rejected_token_is_worth_a_message()
    {
        _kash.Connect(Me, inBriefing: true);

        _kash.Client.Result = new KashReadResult.Unavailable("HTTP 503");
        Assert.True((await BuildAsync()).IsEmpty);

        _kash.Client.Result = new KashReadResult.TokenRejected();
        var content = await BuildAsync();
        Assert.True(content.IsEmpty);
        Assert.Contains("Reconéctalo en Configuración", BriefingMessage.EmptyAnswer(content));
    }

    /// <summary>specs/briefing «Solo un cargo de mañana». El nombre lo escribe el usuario en Kash.</summary>
    [Fact]
    public async Task A_charge_alone_is_worth_a_message_and_its_name_is_escaped()
    {
        _kash.Connect(Me, inBriefing: true);
        _kash.Says(charges: [new(new DateTime(2026, 12, 24), 9m, "<b>Luz & gas</b>")]);

        Assert.Contains("Mañana se cobra &lt;b&gt;Luz &amp; gas&lt;/b&gt;: 9,00 €", BriefingMessage.Text(await BuildAsync(), null));
    }
}

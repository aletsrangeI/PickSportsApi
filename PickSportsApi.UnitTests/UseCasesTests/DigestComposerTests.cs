using Domain.Common;
using Domain.Entities;
using DTO.Notifications;
using FluentAssertions;
using UseCases.Notifications;
using Xunit;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>
/// SPEC-030: compositor del resumen. Fija los textos del plan 2.6: un solo item conserva su
/// texto; todos RESULT -> "{aciertos} de {total} aciertos · {Q} {a}/{t} [y N más]"; mezcla ->
/// conteo por categoria en espanol. DataJson nulo o invalido cuenta como fallo y no lanza.
/// </summary>
public class DigestComposerTests
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [1] = "Apertura MX",
        [2] = "Liga Pro",
        [3] = "Alfa",
        [4] = "Beta",
        [5] = "Gamma",
        [6] = "Delta"
    };

    private static NotificationInboxItem Item(
        string category,
        string title = "titulo original",
        string message = "mensaje original",
        string? url = null,
        int? quinielaId = null,
        string? dataJson = null) => new()
    {
        Active = true,
        UserId = 9,
        Category = category,
        GroupKey = $"{category}:test",
        QuinielaId = quinielaId,
        Title = title,
        Message = message,
        Url = url,
        DataJson = dataJson,
        DecisionReason = NotificationDecisionReasons.QuietHours,
        DateLocal = "2026-11-17"
    };

    /// <summary>Item RESULT con DataJson {"quinielaId":..,"isHit":..} como lo produce el worker.</summary>
    private static NotificationInboxItem ResultItem(int quinielaId, bool isHit) => Item(
        NotificationCategories.Result,
        isHit ? "¡Acertaste!" : "Fallaste",
        "detalle del partido",
        "/standings",
        quinielaId,
        $"{{\"quinielaId\":{quinielaId},\"isHit\":{(isHit ? "true" : "false")}}}");

    /// <summary>Lee una propiedad del Data anonimo del payload (type/count).</summary>
    private static object? DataValue(PushNotificationPayload payload, string property) =>
        payload.Data?.GetType().GetProperty(property)?.GetValue(payload.Data);

    // ---------------------------------------------------------------- 0 y 1 items

    [Fact]
    public void Compose_SinPendientes_DevuelveNull()
    {
        // Arrange
        var pending = new List<NotificationInboxItem>();

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert
        payload.Should().BeNull();
    }

    [Fact]
    public void Compose_UnSoloItem_ConservaTituloMensajeYUrl()
    {
        // Arrange
        var pending = new List<NotificationInboxItem>
        {
            Item(NotificationCategories.Result, "¡Acertaste!", "AME 2 - 1 CHI", "/standings")
        };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert: se envia el texto individual de siempre.
        payload.Should().NotBeNull();
        payload!.Title.Should().Be("¡Acertaste!");
        payload.Message.Should().Be("AME 2 - 1 CHI");
        payload.Url.Should().Be("/standings");
        payload.Tag.Should().Be("DIGEST");
        DataValue(payload, "type").Should().Be("digest");
        Convert.ToInt32(DataValue(payload, "count")).Should().Be(1);
    }

    [Fact]
    public void Compose_UnSoloItem_DeCualquierCategoria_ConservaSuTexto()
    {
        // Arrange: un solo WEEK_OPEN no se convierte en conteo.
        var pending = new List<NotificationInboxItem>
        {
            Item(NotificationCategories.WeekOpen, "Jornada 5 abierta", "Ya puedes llenar", "/fixtures?weekId=5")
        };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert
        payload!.Title.Should().Be("Jornada 5 abierta");
        payload.Message.Should().Be("Ya puedes llenar");
        payload.Url.Should().Be("/fixtures?weekId=5");
        payload.Tag.Should().Be("DIGEST");
    }

    [Fact]
    public void Compose_UnSoloItem_ConUrlNula_LaMantiene()
    {
        // Arrange
        var pending = new List<NotificationInboxItem> { Item(NotificationCategories.Social) };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert
        payload!.Url.Should().BeNull();
        payload.Tag.Should().Be("DIGEST");
    }

    // ---------------------------------------------------------------- todos RESULT

    [Fact]
    public void Compose_TodosResultados_MensajeConAciertosPorQuiniela()
    {
        // Arrange: Apertura MX 2/3 y Liga Pro 1/2.
        var pending = new List<NotificationInboxItem>
        {
            ResultItem(1, true),
            ResultItem(1, true),
            ResultItem(1, false),
            ResultItem(2, true),
            ResultItem(2, false)
        };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert
        payload!.Title.Should().Be("📊 Resultados de tus quinielas");
        payload.Message.Should().Be("3 de 5 aciertos · Apertura MX 2/3 · Liga Pro 1/2");
        payload.Url.Should().Be("/standings");
        payload.Tag.Should().Be("DIGEST");
        DataValue(payload, "type").Should().Be("digest");
        Convert.ToInt32(DataValue(payload, "count")).Should().Be(5);
    }

    [Fact]
    public void Compose_TodosResultados_OrdenaPorMasItemsPrimero()
    {
        // Arrange: Beta tiene 3 items y Alfa 1; Alfa va antes alfabeticamente pero pierde por cantidad.
        var pending = new List<NotificationInboxItem>
        {
            ResultItem(3, true),
            ResultItem(4, true),
            ResultItem(4, true),
            ResultItem(4, false)
        };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert
        payload!.Message.Should().Be("3 de 4 aciertos · Beta 2/3 · Alfa 1/1");
    }

    [Fact]
    public void Compose_TodosResultados_EmpatePorNombre()
    {
        // Arrange: Alfa y Beta empatan con 2 items cada una.
        var pending = new List<NotificationInboxItem>
        {
            ResultItem(4, true),
            ResultItem(4, false),
            ResultItem(3, true),
            ResultItem(3, true)
        };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert: empate en items -> orden alfabetico.
        payload!.Message.Should().Be("3 de 4 aciertos · Alfa 2/2 · Beta 1/2");
    }

    [Fact]
    public void Compose_TodosResultados_ConMasDeDosQuinielas_AgregaYNMas()
    {
        // Arrange: 4 quinielas; se muestran 2 y quedan 2 mas.
        var pending = new List<NotificationInboxItem>
        {
            ResultItem(3, true),
            ResultItem(3, true),
            ResultItem(4, true),
            ResultItem(4, true),
            ResultItem(5, true),
            ResultItem(6, true)
        };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert: "y N más" cuenta QUINIELAS restantes, no items.
        payload!.Message.Should().Be("6 de 6 aciertos · Alfa 2/2 · Beta 2/2 y 2 más");
        Convert.ToInt32(DataValue(payload, "count")).Should().Be(6);
    }

    [Fact]
    public void Compose_TodosResultados_QuinielaSinNombre_UsaTuQuiniela()
    {
        // Arrange: la quiniela 99 no esta en el diccionario de nombres.
        var pending = new List<NotificationInboxItem>
        {
            ResultItem(99, true),
            ResultItem(99, false)
        };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert
        payload!.Message.Should().Be("1 de 2 aciertos · tu quiniela 1/2");
    }

    [Fact]
    public void Compose_TodosResultados_DataJsonNulo_CuentaComoFallo()
    {
        // Arrange: un acierto y un item sin DataJson.
        var pending = new List<NotificationInboxItem>
        {
            ResultItem(1, true),
            Item(NotificationCategories.Result, quinielaId: 1, dataJson: null)
        };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert: no lanza y cuenta como fallo en esa quiniela.
        payload!.Message.Should().Be("1 de 2 aciertos · Apertura MX 1/2");
    }

    [Theory]
    [InlineData("{{ no es json")]
    [InlineData("no es json")]
    [InlineData("null")]
    [InlineData("123")]
    [InlineData("[1,2]")]
    [InlineData("")]
    public void Compose_TodosResultados_DataJsonInvalido_CuentaComoFallo(string dataJson)
    {
        // Arrange: DataJson corrupto no debe romper el resumen.
        var pending = new List<NotificationInboxItem>
        {
            ResultItem(1, true),
            Item(NotificationCategories.Result, quinielaId: 1, dataJson: dataJson)
        };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert
        payload!.Message.Should().Be("1 de 2 aciertos · Apertura MX 1/2");
    }

    [Fact]
    public void Compose_TodosResultados_DataJsonSinQuinielaId_UsaLaDelItem()
    {
        // Arrange: DataJson valido sin quinielaId cae a la quiniela del item.
        var pending = new List<NotificationInboxItem>
        {
            Item(NotificationCategories.Result, quinielaId: 1, dataJson: "{\"isHit\":true}"),
            Item(NotificationCategories.Result, quinielaId: 1, dataJson: "{\"isHit\":true}")
        };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert
        payload!.Message.Should().Be("2 de 2 aciertos · Apertura MX 2/2");
    }

    [Fact]
    public void Compose_TodosResultados_QuinielaDelDataJsonAgrupaLosItems()
    {
        // Arrange: los DataJson dicen quiniela 2 aunque el item 1 declare la 1.
        var pending = new List<NotificationInboxItem>
        {
            Item(NotificationCategories.Result, quinielaId: 1, dataJson: "{\"quinielaId\":2,\"isHit\":true}"),
            Item(NotificationCategories.Result, quinielaId: 2, dataJson: "{\"quinielaId\":2,\"isHit\":false}")
        };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert: se agrupan en la quiniela del DataJson.
        payload!.Message.Should().Be("1 de 2 aciertos · Liga Pro 1/2");
    }

    // ---------------------------------------------------------------- mezcla de categorias

    [Fact]
    public void Compose_MezclaDeCategorias_TituloConTotalYConteo()
    {
        // Arrange: 3 resultados, 1 jornada y 2 avisos, en ese orden de llegada.
        var pending = new List<NotificationInboxItem>
        {
            ResultItem(1, true),
            ResultItem(2, false),
            ResultItem(1, false),
            Item(NotificationCategories.WeekOpen, quinielaId: 1),
            Item(NotificationCategories.Deadline, quinielaId: 1),
            Item(NotificationCategories.Deadline, quinielaId: 2)
        };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert: conteo por categoria en el orden en que aparecen.
        payload!.Title.Should().Be("🔔 Tienes 6 novedades");
        payload.Message.Should().Be("3 resultados, 1 jornada, 2 avisos urgentes");
        payload.Url.Should().Be("/notifications");
        payload.Tag.Should().Be("DIGEST");
        DataValue(payload, "type").Should().Be("digest");
        Convert.ToInt32(DataValue(payload, "count")).Should().Be(6);
    }

    [Fact]
    public void Compose_Mezcla_SingularEnCadaCategoria()
    {
        // Arrange
        var pending = new List<NotificationInboxItem>
        {
            Item(NotificationCategories.Result),
            Item(NotificationCategories.WeekOpen)
        };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert
        payload!.Title.Should().Be("🔔 Tienes 2 novedades");
        payload.Message.Should().Be("1 resultado, 1 jornada");
    }

    [Fact]
    public void Compose_Mezcla_StandingsCuentaComoJornada()
    {
        // Arrange
        var pending = new List<NotificationInboxItem>
        {
            Item(NotificationCategories.Result),
            Item(NotificationCategories.Standings)
        };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert: WEEK_OPEN y STANDINGS se cuentan como jornadas.
        payload!.Message.Should().Be("1 resultado, 1 jornada");
    }

    [Fact]
    public void Compose_Mezcla_CartelerasSingularYPlural()
    {
        // Arrange
        var pending = new List<NotificationInboxItem>
        {
            Item(NotificationCategories.Roundup),
            Item(NotificationCategories.Roundup),
            Item(NotificationCategories.Result)
        };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert
        payload!.Message.Should().Be("2 carteleras, 1 resultado");
    }

    [Fact]
    public void Compose_Mezcla_AvisoUrgenteSingular()
    {
        // Arrange
        var pending = new List<NotificationInboxItem>
        {
            Item(NotificationCategories.Deadline),
            Item(NotificationCategories.Result)
        };

        // Act
        var payload = DigestComposer.Compose(pending, Names);

        // Assert
        payload!.Message.Should().Be("1 aviso urgente, 1 resultado");
    }

    [Fact]
    public void Compose_Mezcla_SocialSingularYPlural()
    {
        // Arrange
        var soloSocial = new List<NotificationInboxItem>
        {
            Item(NotificationCategories.Social),
            Item(NotificationCategories.Social),
            Item(NotificationCategories.Social)
        };

        var socialUno = new List<NotificationInboxItem>
        {
            Item(NotificationCategories.Social),
            Item(NotificationCategories.Result)
        };

        // Act
        var plural = DigestComposer.Compose(soloSocial, Names);
        var singular = DigestComposer.Compose(socialUno, Names);

        // Assert
        plural!.Message.Should().Be("3 novedades sociales");
        plural.Title.Should().Be("🔔 Tienes 3 novedades");
        singular!.Message.Should().Be("1 novedad social, 1 resultado");
    }
}

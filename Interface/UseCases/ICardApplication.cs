using Common;
using DTO.Cards;

namespace Interface.UseCases;

/// <summary>SPEC-032: álbum, sobres e imágenes de las cartas coleccionables.</summary>
public interface ICardApplication
{
    /// <summary>Álbum del usuario en la quiniela. Antes de responder entrega los sobres ganados que falten.</summary>
    Task<Response<CardAlbumDto>> GetAlbumAsync(int quinielaId, int userId, CancellationToken ct = default);

    /// <summary>Abre un sobre propio. Repetir la llamada devuelve el mismo contenido.</summary>
    Task<Response<OpenedPackDto>> OpenPackAsync(int quinielaId, int packId, int userId, CancellationToken ct = default);

    /// <summary>Enciende o apaga las cartas. Solo OWNER o ADMIN de la quiniela, o ADMIN global.</summary>
    Task<Response<bool>> SetEnabledAsync(int quinielaId, int userId, bool enabled, CancellationToken ct = default);

    /// <summary>Imagen propia de la carta o, si no tiene, la de su carta base. Null si no hay ninguna.</summary>
    Task<CardImageDto?> GetImageAsync(int cardNumber, bool thumbnail, CancellationToken ct = default);
}

/// <summary>Azar del reparto; se sustituye en pruebas.</summary>
public interface ICardRandom
{
    /// <summary>Entero uniforme en [0, maxExclusive).</summary>
    int Next(int maxExclusive);
}
using Common;
using DTO.Champions;

namespace Interface.UseCases;

public interface IChampionApplication
{
    /// <summary>Temporadas cerradas (campeon de quiniela y/o duelos cerrados) de las quinielas donde el usuario es miembro activo.</summary>
    Task<Response<ChampionsHallDto>> GetChampionsHallAsync(int userId);

    /// <summary>Anuncia al campeon de duelos si la temporada de duelos esta cerrada. Idempotente por (QuinielaId, SeasonId, Kind).</summary>
    Task AnnounceDuelChampionAsync(int quinielaId, int seasonId);

    /// <summary>Anuncia al campeon de la quiniela si la temporada esta finalizada. Idempotente por (QuinielaId, SeasonId, Kind).</summary>
    Task AnnounceQuinielaChampionAsync(int quinielaId, int seasonId);

    /// <summary>Define la copa y el castigo del campeon de la quiniela de una temporada finalizada. Solo el campeon puede editarlos.</summary>
    Task<Response<ChampionCardDto>> UpdateQuinielaCupAsync(int quinielaId, int userId, UpdateQuinielaCupDto request);
}

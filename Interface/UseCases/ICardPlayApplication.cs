using Common;
using DTO.Cards;

namespace Interface.UseCases;

/// <summary>SPEC-032, entrega 2: uso de los efectos de las cartas.</summary>
public interface ICardPlayApplication
{
    /// <summary>Qué puede jugar el usuario en la jornada (la vigente si weekId es null) y las cartas ya visibles de todos.</summary>
    Task<Response<CardPlayStateDto>> GetStateAsync(int quinielaId, int? weekId, int userId, CancellationToken ct = default);

    /// <summary>Usa una copia. Si se rechaza, la copia no se gasta.</summary>
    Task<Response<CardUseDto>> UseAsync(int quinielaId, int userId, UseCardRequestDto request, CancellationToken ct = default);

    /// <summary>Elige o cambia el pick de «Lesionado en el calentamiento» hasta que empiece el partido.</summary>
    Task<Response<CardUseDto>> ChooseReservedPickAsync(int quinielaId, int userId, int useId, string pickAbbr, CancellationToken ct = default);
}
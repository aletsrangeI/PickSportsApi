using Common;
using DTO.Quiniela;

namespace Interface.UseCases;

/// <summary>SPEC-036: baja silenciosa de un integrante, solo entre torneos y solo por el dueño.</summary>
public interface IMemberRemovalApplication
{
    Task<Response<RemoveMemberStatus>> RemoveAsync(int quinielaId, int memberId, int requestingUserId, CancellationToken ct = default);
}
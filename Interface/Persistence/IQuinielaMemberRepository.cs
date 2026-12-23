using Domain.Entities;

namespace Interface.Persistence;

public interface IQuinielaMemberRepository : IGenericRepository<QuinielaMember>
{
    Task<QuinielaMember?> GetMembershipAsync(int quinielaId, int userId);
    Task<IEnumerable<QuinielaMember>> GetMembersAsync(int quinielaId);
    Task<IEnumerable<QuinielaMember>> GetByUserIdAsync(int userId);

    /// <summary>SPEC-036: membresía dada de baja (Active = false) de ese usuario en la quiniela, rastreada y con User; null si no hay.</summary>
    Task<QuinielaMember?> GetInactiveMembershipAsync(int quinielaId, int userId);

    /// <summary>
    /// SPEC-036 R14: pasa picks, galardones y duelos de una membresía a otra de la misma quiniela y guarda.
    /// Se usa al vincular una cuenta migrada con alguien que ya tenía una membresía dada de baja.
    /// </summary>
    Task TransferHistoryAsync(int fromMemberId, int toMemberId);
}

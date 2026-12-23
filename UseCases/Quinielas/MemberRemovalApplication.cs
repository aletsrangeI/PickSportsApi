using Common;
using Domain.Entities;
using DTO.Quiniela;
using Interface.Persistence;
using Interface.UseCases;

namespace UseCases.Quinielas;

/// <summary>SPEC-036: baja silenciosa de un integrante entre torneos. No envía avisos de ningún tipo.</summary>
public class MemberRemovalApplication : IMemberRemovalApplication
{
    private const string MemberNotFoundMessage = "Miembro no encontrado en esta quiniela.";

    private readonly IUnitOfWork _unitOfWork;
    private readonly IDuelApplication _duelApplication;
    private readonly IChallengeApplication _challengeApplication;

    public MemberRemovalApplication(
        IUnitOfWork unitOfWork,
        IDuelApplication duelApplication,
        IChallengeApplication challengeApplication)
    {
        _unitOfWork = unitOfWork;
        _duelApplication = duelApplication;
        _challengeApplication = challengeApplication;
    }

    public async Task<Response<RemoveMemberStatus>> RemoveAsync(int quinielaId, int memberId, int requestingUserId, CancellationToken ct = default)
    {
        var quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId);
        if (quiniela == null) return Result(RemoveMemberStatus.NotFound, MemberNotFoundMessage);

        if (quiniela.OwnerId != requestingUserId)
            return Result(RemoveMemberStatus.NotOwner, "Solo el dueño puede eliminar integrantes.");

        var member = await _unitOfWork.QuinielaMembers.GetAsync(memberId);
        if (member == null || !member.Active || member.QuinielaId != quinielaId)
            return Result(RemoveMemberStatus.NotFound, MemberNotFoundMessage);

        if (member.UserId == requestingUserId)
            return Result(RemoveMemberStatus.SelfRemoval, "No puedes eliminarte de tu propia quiniela.");

        if (!await IsWindowOpenAsync(quiniela))
            return Result(RemoveMemberStatus.OutsideWindow, "Solo puedes eliminar integrantes entre torneos, antes del primer partido.");

        // Todo o nada: la baja, los pronósticos, las cartas jugadas, los duelos y los retos (R11).
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            member.Active = false;
            member.LastModifiedBy = $"user:{requestingUserId}";
            if (!await _unitOfWork.QuinielaMembers.UpdateAsync(member))
                throw new InvalidOperationException("No se pudo guardar la baja del integrante.");

            await _unitOfWork.Picks.DeleteByMemberAsync(quinielaId, memberId);
            await _unitOfWork.CardUses.DeleteByMemberAsync(quinielaId, memberId, ct);
            await _duelApplication.RescheduleWithoutMemberAsync(quinielaId, memberId);
            await _challengeApplication.RemoveMemberFromOpenChallengesAsync(quinielaId, memberId, ct);

            await _unitOfWork.CommitTransactionAsync(ct);
        }
        catch (Exception)
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            return Result(RemoveMemberStatus.Failed, "No se pudo eliminar al integrante. No se modificó nada.");
        }

        return Result(RemoveMemberStatus.Removed, "Integrante eliminado.");
    }

    private async Task<bool> IsWindowOpenAsync(Quiniela quiniela)
    {
        Season? season = null;
        IReadOnlyList<Week> weeks = Array.Empty<Week>();
        if (quiniela.SeasonId is int seasonId)
        {
            season = await _unitOfWork.Seasons.GetAsync(seasonId);
            weeks = await _unitOfWork.Weeks.GetBySeasonAsync(seasonId);
        }

        return MemberRemovalWindow.IsOpen(quiniela, season, weeks, DateTime.UtcNow);
    }

    private static Response<RemoveMemberStatus> Result(RemoveMemberStatus status, string message) => new()
    {
        isSuccess = status == RemoveMemberStatus.Removed,
        Message = message,
        Data = status
    };
}
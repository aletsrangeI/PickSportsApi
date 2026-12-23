namespace DTO.Quiniela;

public class QuinielaDetailDto : QuinielaResponseDto
{
    public int? CurrentUserMemberId { get; set; }
    /// <summary>SPEC-036: verdadero solo para el dueño y dentro de la ventana entre torneos.</summary>
    public bool CanRemoveMembers { get; set; }
    public List<QuinielaMemberDto> Members { get; set; } = new();
}

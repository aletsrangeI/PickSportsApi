namespace DTO.Quiniela;

/// <summary>SPEC-036: resultado de eliminar a un integrante. El controlador lo traduce a código HTTP.</summary>
public enum RemoveMemberStatus
{
    Removed = 0,
    NotOwner = 1,
    NotFound = 2,
    OutsideWindow = 3,
    SelfRemoval = 4,
    Failed = 5
}
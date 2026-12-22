namespace Interface.Providers;

/// <summary>
/// Traduce los estados de partido del proveedor externo al dominio de PickSports.
/// </summary>
public interface IProviderStatusMapper
{
    /// <summary>
    /// Mapea el estado del proveedor (<c>not_started</c>, <c>running</c>, <c>finished</c>, <c>postponed</c>, <c>canceled</c>)
    /// al estado interno (<c>pre</c>, <c>in</c>, <c>post</c>, <c>postponed</c>).
    /// </summary>
    string ToStatusState(string providerStatus);
}

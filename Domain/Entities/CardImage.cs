namespace Domain.Entities;

/// <summary>SPEC-032: imagen de una carta. Vive en la base, tras inicio de sesión; nunca en el repositorio.</summary>
public class CardImage
{
    public int Id { get; set; }
    /// <summary>Número en CardCatalog. Una versión rara sin imagen propia usa la de su carta base.</summary>
    public int CardNumber { get; set; }
    public string ContentType { get; set; } = null!;
    public byte[] Data { get; set; } = null!;
    public byte[] ThumbData { get; set; } = null!;
    public string? Author { get; set; }
    public string? License { get; set; }
    public string? SourceUrl { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
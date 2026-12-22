using System.Text;
using FluentAssertions;
using Xunit;

namespace PickSportsApi.UnitTests.UseCasesTests.Knockout;

/// <summary>
/// Regla de la fase 2: los códigos de eliminatoria viven solo en <c>Domain/Common/KnockoutFormatCodes.cs</c>.
/// Un modelo ya inventó un literal distinto ("NHL_BEST_OF_SEVEN"); esta prueba lo detecta antes del commit.
/// </summary>
public class KnockoutFormatCodesLintTests
{
    private static readonly string[] ForbiddenLiterals = { "\"LOL_DOUBLE_ELIM\"", "\"LOL_SINGLE_ELIM\"" };
    private static readonly string[] ProductionFolders = { "UseCases", "WebApi", "Persistence" };

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PickSportsApi.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("No se encontro PickSportsApi.sln subiendo desde el directorio de pruebas.");
    }

    [Fact]
    public void ProductionSources_DoNotRepeatLolFormatCodeLiterals()
    {
        // Arrange
        var root = FindRepoRoot();
        var separator = Path.DirectorySeparatorChar;
        var allowedFile = Path.Combine(root, "Domain", "Common", "KnockoutFormatCodes.cs");

        var files = ProductionFolders
            .Select(folder => Path.Combine(root, folder))
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{separator}obj{separator}") && !file.Contains($"{separator}bin{separator}"))
            .Where(file => !file.Contains($"{separator}Migrations{separator}"))
            .Where(file => !string.Equals(file, allowedFile, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Act
        var offenders = files
            .Where(file =>
            {
                var text = File.ReadAllText(file, Encoding.UTF8);
                return ForbiddenLiterals.Any(literal => text.Contains(literal, StringComparison.Ordinal));
            })
            .Select(file => Path.GetRelativePath(root, file))
            .ToList();

        // Assert
        files.Should().NotBeEmpty();
        offenders.Should().BeEmpty("los códigos de formato deben salir de KnockoutFormatCodes y no repetirse como literales");
    }
}

namespace PickSportsApi.UnitTests.UseCasesTests.Esports;

/// <summary>
/// Carga archivos de prueba de PandaScore copiados al directorio de salida de las pruebas unitarias.
/// </summary>
internal static class FixtureLoader
{
    /// <summary>
    /// Lee el contenido completo de un fixture JSON ubicado en <c>Fixtures/Esports</c>.
    /// </summary>
    public static string ReadAllText(string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Esports", fileName);
        return File.ReadAllText(path);
    }
}

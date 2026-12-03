namespace DicomMigrator.Web.Services;

/// <summary>
/// Versión de las bibliotecas que se muestran en pantalla, leída del ensamblado cargado:
/// así no hay que cambiar los textos a mano al actualizar un paquete.
/// </summary>
public static class LibraryVersions
{
    public static readonly string FoDicom   = Of(typeof(FellowOakDicom.DicomFile));
    public static readonly string ClosedXml = Of(typeof(ClosedXML.Excel.XLWorkbook));

    private static string Of(Type type) => type.Assembly.GetName().Version?.ToString(3) ?? "";
}

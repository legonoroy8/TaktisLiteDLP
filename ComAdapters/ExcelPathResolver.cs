// ComAdapters/ExcelPathResolver.cs
namespace TaktisLiteDLP.ComAdapters
{
    public sealed class ExcelPathResolver : IActiveDocPathResolver
    {
        public bool CanHandle(uint pid, string processPathLower)
            => processPathLower.EndsWith("\\excel.exe");

        public bool TryGetActiveDocumentPath(out string fullPath, out string source)
        {
            fullPath = ""; source = "Excel COM";
            try
            {
                if (!ComHelpers.TryGetActiveObject("Excel.Application", out var obj)) return false;
                dynamic app = obj;
                dynamic wb = app?.ActiveWorkbook;
                if (wb == null) return false;

                fullPath = (string)wb.FullName;
                return !string.IsNullOrWhiteSpace(fullPath);
            }
            catch { return false; }
        }
    }
}

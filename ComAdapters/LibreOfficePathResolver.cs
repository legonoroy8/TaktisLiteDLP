// ComAdapters/LibreOfficePathResolver.cs
namespace TaktisLiteDLP.ComAdapters
{
    public sealed class LibreOfficePathResolver : IActiveDocPathResolver
    {
        public bool CanHandle(uint pid, string processPathLower)
            => processPathLower.EndsWith("\\soffice.bin")
            || processPathLower.EndsWith("\\swriter.exe")
            || processPathLower.EndsWith("\\scalc.exe")
            || processPathLower.EndsWith("\\simpress.exe")
            || processPathLower.EndsWith("\\sbase.exe")
            || processPathLower.EndsWith("\\sdraw.exe")
            || processPathLower.EndsWith("\\smath.exe");

        public bool TryGetActiveDocumentPath(out string fullPath, out string source)
        {
            fullPath = ""; source = "LibreOffice UNO";
            try
            {
                if (!ComHelpers.TryCreateObject("com.sun.star.ServiceManager", out var svc)) return false;
                dynamic desktop = ((dynamic)svc).createInstance("com.sun.star.frame.Desktop");
                dynamic doc = desktop?.getCurrentComponent();
                if (doc == null) return false;

                string url = (string)doc.getURL();
                fullPath = ComHelpers.NormalizeFileUrlToPath(url);
                return !string.IsNullOrWhiteSpace(fullPath);
            }
            catch { return false; }
        }
    }
}

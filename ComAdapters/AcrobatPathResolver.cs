// ComAdapters/AcrobatPathResolver.cs
namespace TaktisLiteDLP.ComAdapters
{
    public sealed class AcrobatPathResolver : IActiveDocPathResolver
    {
        public bool CanHandle(uint pid, string processPathLower)
            => processPathLower.EndsWith("\\acrobat.exe"); // Full Acrobat only (not Reader)

        public bool TryGetActiveDocumentPath(out string fullPath, out string source)
        {
            fullPath = ""; source = "Acrobat IAC";
            try
            {
                if (!ComHelpers.TryGetActiveObject("AcroExch.App", out var appObj)) return false;
                dynamic app = appObj;

                dynamic avDoc = app.GetActiveDoc();        // null if no active doc
                if (avDoc == null) return false;

                dynamic pdDoc = avDoc.GetPDDoc();
                if (pdDoc == null) return false;

                try { fullPath = (string)pdDoc.GetFileName(); } catch { /* ignore */ }
                if (string.IsNullOrWhiteSpace(fullPath))
                {
                    try { fullPath = (string)pdDoc.FullName; } catch { /* ignore */ }
                }
                return !string.IsNullOrWhiteSpace(fullPath);
            }
            catch { return false; }
        }
    }
}

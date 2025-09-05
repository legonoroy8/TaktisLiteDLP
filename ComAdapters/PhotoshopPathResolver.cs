// ComAdapters/PhotoshopPathResolver.cs
namespace TaktisLiteDLP.ComAdapters
{
    public sealed class PhotoshopPathResolver : IActiveDocPathResolver
    {
        public bool CanHandle(uint pid, string processPathLower)
            => processPathLower.EndsWith("\\photoshop.exe");

        public bool TryGetActiveDocumentPath(out string fullPath, out string source)
        {
            fullPath = ""; source = "Photoshop COM";
            try
            {
                if (!ComHelpers.TryGetActiveObject("Photoshop.Application", out var obj)) return false;
                dynamic app = obj;
                dynamic doc = app?.ActiveDocument;
                if (doc == null) return false;

                fullPath = (string)doc.FullName;
                return !string.IsNullOrWhiteSpace(fullPath);
            }
            catch { return false; }
        }
    }
}
